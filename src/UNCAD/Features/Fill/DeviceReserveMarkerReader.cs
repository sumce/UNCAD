using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Core.Fill;
using UNCAD.Infra;

namespace UNCAD.Features.Fill
{
    /// <summary>
    /// 从本次框选的统计文字里找老版设备内预留标记（横排毫米数文字，D-043）。
    /// 只看 selection.TextIds（用户本次框选范围，与统计同一输入），
    /// 不做全图扫描——万框图纸性能零增加；识别与决策口径见 DeviceReserveMarker。
    /// </summary>
    internal static class DeviceReserveMarkerReader
    {
        internal sealed class Result
        {
            /// <summary>识别出的候选（含待删除实体与毫米值）。</summary>
            public List<DeviceReserveMarkerHit> Hits { get; } =
                new List<DeviceReserveMarkerHit>();
            /// <summary>候选对应的文字实体（吸收后在写事务里删除）。</summary>
            public List<ObjectId> EntityIds { get; } = new List<ObjectId>();
        }

        /// <summary>批量扫描前按各框的统计文字判定预留。复用同一批候选，避免预留抢占线段。</summary>
        internal static Dictionary<FrameRegionGroup, Result> CollectByFrame(CadContext ctx,
            IReadOnlyList<FrameRegionGroup> regions, Func<FrameRegionGroup, bool> excludeSole,
            out HashSet<ObjectId> excluded)
        {
            var result = new Dictionary<FrameRegionGroup, Result>();
            excluded = new HashSet<ObjectId>();
            using var tr = ctx.Db.TransactionManager.StartOpenCloseTransaction();
            var dbText = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(DBText));
            var mText = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(MText));
            foreach (var region in regions)
            {
                if (!excludeSole(region)) continue;
                var textIds = region.EntityIds.Where(id =>
                {
                    if (id.IsNull || !id.IsValid || id.IsErased) return false;
                    var type = id.ObjectClass;
                    return type.IsDerivedFrom(dbText) || type.IsDerivedFrom(mText);
                }).ToArray();
                var markers = Collect(tr, textIds);
                result[region] = markers;
                if (markers.Hits.Count == 1) excluded.Add(markers.EntityIds[0]);
            }
            return result;
        }

        /// <summary>扫描统计文字集；skipIds 用于排除图框属性派生文字等非标记来源。</summary>
        internal static Result Collect(Transaction transaction, ObjectId[] textIds)
        {
            var result = new Result();
            if (transaction == null || textIds == null || textIds.Length == 0)
                return result;
            foreach (ObjectId id in textIds)
            {
                if (!id.IsValid) continue;
                string text;
                double rotation;
                string handle;
                try
                {
                    DBObject source = transaction.GetObject(id, OpenMode.ForRead);
                    // U1B 文字即使手改成水平裸毫米数，仍属于软管，不能吸收或删除。
                    if (HoseCadService.IsHoseLabel(source as Entity)) continue;
                    // 3.2.0.6（审计修复）：带 U1LX 线关联的文字 = UNCAD 自己生成的
                    // U1L/U1LX 毫米标注，不是现场手写的设备预留标。水平线的标注
                    //（正交草图的 "2000mm" 等）与 D-043 判据完全同形，不排除会被
                    // 当预留标吸收：文字被删、长度从米数统计剔除，一箭三伤。
                    // 判据本身不动（决策口径），读侧按来源排除。
                    // 3.3.3.1（现场修复"识别不到横着的毫米标"，用户两日日志版本
                    // 指纹定位 3.2.0.6 排除口随升级生效）：排除口从"关联字符串
                    // 非空"收窄为"关联解析到本图活着的电缆线段"。旧判把
                    // 垃圾关联一并当真——ObjectId.Null 存出的句柄字面量 "0"、
                    // 线已删除的悬空句柄、跨文件/复制图框带来的陈旧句柄
                    // （UNCAD_MARKER_DIAG 在真实图纸点名），现场文字沾上任何一种
                    // 就永远进不了吸收候选。句柄解析不出实体/实体非线类 = 不在役，
                    // 按现场可见意图放行（D-052 附录 7 口径）。
                    if (AssociatedLineIsLive(source, transaction))
                        continue;
                    switch (source)
                    {
                        case DBText dbText:
                            text = dbText.TextString ?? "";
                            rotation = dbText.Rotation;
                            handle = dbText.Handle.ToString();
                            break;
                        case MText mText:
                            // 3.2.0.2：先剥格式码再判据——旧版软件写的 MText 常带
                            // {\f字体;…}/\A 对齐码，原始 Contents 永远过不了纯数字
                            // 判据（统计链路一直有 CleanMText，这里漏了；用户报告
                            // 老框毫米标不被吸收的候选根因之一）。
                            text = UNCAD.Core.Text.TextParser.CleanMText(
                                mText.Contents ?? "");
                            rotation = mText.Rotation;
                            handle = mText.Handle.ToString();
                            break;
                        default:
                            continue;
                    }
                }
                catch (System.Exception)
                {
                    continue;   // 单个文字读不出不影响整批识别
                }
                if (!DeviceReserveMarker.IsHorizontal(rotation)) continue;
                if (!DeviceReserveMarker.TryParseMillimeters(text, out double millimeters))
                    continue;
                result.Hits.Add(new DeviceReserveMarkerHit(handle, text.Trim(), millimeters));
                result.EntityIds.Add(id);
            }
            return result;
        }

        /// <summary>
        /// 文字的 U1LX 关联是否指向本图里活着的电缆线段。
        /// 空关联/"0"/解析失败/悬空句柄/指向非线实体 → false（不算在役标注，
        /// 不阻止该文字进入设备预留标候选）。句柄按 16 进制解析（AutoCAD 句柄
        /// 的存储口径）；数据库从 source 实体反取（事务对象不带 Database）。
        /// </summary>
        private static bool AssociatedLineIsLive(DBObject source,
            Transaction transaction)
        {
            string associated = UNCAD.Cad.QuickLine.QuickLineMetadataStore
                .ReadAssociatedLineHandle(source);
            if (string.IsNullOrWhiteSpace(associated)) return false;
            long parsed;
            try
            {
                parsed = Convert.ToInt64(associated.Trim(), 16);
            }
            catch (FormatException) { return false; }
            catch (OverflowException) { return false; }
            if (parsed <= 0) return false;
            try
            {
                ObjectId lineId = source.Database.GetObjectId(false,
                    new Autodesk.AutoCAD.DatabaseServices.Handle(parsed), 0);
                if (lineId.IsNull || !lineId.IsValid) return false;
                DBObject resolved = transaction.GetObject(lineId, OpenMode.ForRead);
                // 与 QuickLineCadService 的 U1LX 路由类型一致。三维多段线、样条
                // 也可在连续填写中生成关联标注，不能把这些长度当作手写预留删除。
                return resolved != null && !resolved.IsErased
                    && (resolved is Line || resolved is Polyline
                        || resolved is Polyline3d || resolved is Spline);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>便捷入口：自开只读事务扫描（调用点没有现成读事务时用）。</summary>
        internal static Result CollectInSelection(CadContext ctx, ObjectId[] textIds)
        {
            var result = new Result();
            if (ctx == null || textIds == null || textIds.Length == 0) return result;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                result = Collect(transaction, textIds);
                transaction.Commit();
            }
            return result;
        }

        /// <summary>
        /// 在写事务里删除已吸收的标记文字；删除数量打日志。返回删除数。
        /// </summary>
        internal static int EraseAbsorbed(Transaction transaction,
            ObjectId[] entityIds, string commandLabel)
        {
            if (entityIds == null || entityIds.Length == 0) return 0;
            if (transaction == null)
                throw new ArgumentNullException(nameof(transaction));
            int erased = 0;
            foreach (ObjectId id in entityIds)
            {
                string handle = id.IsNull ? "<null>" : id.ToString();
                try
                {
                    if (id.IsNull || !id.IsValid)
                        throw new InvalidOperationException("对象句柄无效");
                    handle = id.Handle.ToString();
                    DBObject entity = transaction.GetObject(id, OpenMode.ForWrite, true);
                    if (!entity.IsErased) entity.Erase();
                    if (!entity.IsErased)
                        throw new InvalidOperationException("删除后实体仍未标记为已删除");
                    erased++;
                }
                catch (System.Exception ex)
                {
                    throw new InvalidOperationException((commandLabel ?? "填充命令")
                        + " 已识别设备预留，但无法删除标记文字（句柄 " + handle
                        + "）；本次图纸写入已回滚。", ex);
                }
            }
            if (erased > 0)
                Log.Info(commandLabel + " 已吸收并删除 " + erased + " 处设备预留标记。");
            return erased;
        }
    }
}
