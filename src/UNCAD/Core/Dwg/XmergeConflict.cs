using UNCAD.Core.Geometry;
using UNCAD.Core.Submission;

namespace UNCAD.Core.Dwg
{
    /// <summary>源句柄只在该 DWG 内有效。合并后的定位使用排版后的边界，避免同句柄串图。</summary>
    internal sealed class XmergeConflict
    {
        internal XmergeConflict(string path, string frame, string tag, string values,
            XLayoutPlacement placement, double elevation)
        {
            FilePath = path;
            FrameHandle = frame;
            MachineId = placement.Item.MachineId;
            Circuit = placement.Item.DeviceName;
            Tag = tag;
            Field = XmergeFrameReadings.FieldName(tag);
            if (tag.Length > 2) Field += " · " + tag;
            Values = values;
            var bounds = placement.Item.Boundary;
            Target = new FrameRectangle(bounds.Key,
                bounds.MinX + placement.TranslationX, bounds.MinY + placement.TranslationY,
                bounds.MaxX + placement.TranslationX, bounds.MaxY + placement.TranslationY);
            Elevation = elevation;
        }

        public string FilePath { get; }
        public string FrameHandle { get; }
        public string MachineId { get; }
        public string Circuit { get; }
        public string Tag { get; }
        public string Field { get; }
        public string Values { get; }
        internal FrameRectangle Target { get; }
        internal double Elevation { get; }
        internal string Description => FilePath + " · 源框 #" + FrameHandle + " · " + MachineId
            + " / " + Circuit + " · " + Field + " · " + Values;
    }
}
