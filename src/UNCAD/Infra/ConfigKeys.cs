namespace UNCAD.Infra
{
    /// <summary>全部配置键的唯一来源（与旧 LISP 插件键名兼容）。</summary>
    public static class ConfigKeys
    {
        // 线段绘制（U1L；注册表键名保持不变以兼容已有设置）
        public const string UnlText = "UNL_TEXT";
        public const string UnlHeight = "UNL_HEIGHT";
        public const string UnlPos = "UNL_POS";
        public const string UnlOffset = "UNL_OFFSET";
        public const string QuickLineFollow = "UNC_U1LX_FOLLOW";
        public const string QuickLineHighlight = "UNC_U1LX_HIGHLIGHT";
        public const string QuickLineRestore = "UNC_U1LX_RESTORE";

        // 桥架标注（U1Q1/U1Q2/U1Q4；注册表键名保持不变）
        public const string UnqHeight = "UNQ_HEIGHT";
        public const string UnqLineOff = "UNQ_LINE_OFF";
        public const string UnqTextOff = "UNQ_TEXT_OFF";
        public const string UnqSide = "UNQ_SIDE"; // "1"=上方(默认) "0"=下方

        // 软管绘制（U1C）：管径独立。D-050（2026-11-09）标注几何拆出独立键；
        // D-050 Amendment（2026-11-15）默认改为与桥架同车道——线管与桥架互斥
        // （有线管的线不会有桥架），上侧、偏移 15 与 U1Q 默认一致，不会重叠。
        // 字高仍与桥架共用。
        public const string ConduitDiameter = "UNC_CONDUIT_DIAMETER";
        public const string ConduitHeight = UnqHeight;
        public const string ConduitLineOff = "UNC_CONDUIT_LINE_OFF";
        public const string ConduitTextOff = "UNC_CONDUIT_TEXT_OFF";
        public const string ConduitSide = "UNC_CONDUIT_SIDE"; // "1"=上方(默认) "0"=下方

        // 拱桥开洞（U1R；注册表键名保持不变）
        public const string UnrDiameter = "UNR_DIAMETER";

        // 软管绘制（U1B，3.3.3 D-054 Amendment）：平面软管轮廓直径，默认 100。
        // 命名跟随 UNC_ 前缀家族（同 UNC_XAUTO_FILL_RATIO）。
        public const string HoseDiameter = "UNC_HOSE_DIAMETER";
        /// <summary>3.3.6：U1U 3D 预览参照层清单（「标签=毫米」分号/换行分隔；空=不画）。</summary>
        public const string PreviewReferenceLevels = "UNC_PREVIEW_REF_LEVELS";

        // 厂房轴网仅用于预览与定位。空排除表/空分段表是显式配置，不能按未配置处理。
        public const string AxisNumberPitch = "UNC_AXIS_NUMBER_PITCH";
        public const string AxisLetterPitch = "UNC_AXIS_LETTER_PITCH";
        public const string AxisSkippedLetters = "UNC_AXIS_SKIPPED_LETTERS";
        public const string AxisZones = "UNC_AXIS_ZONES";

        // Xauto 目标模式占用率（D-053 修订，3.2.0.11）：最终 scale = k_fit ×
        // 占用率，合法域 0.2–1.0，默认 0.88（尽量占满矩形可用区）。
        public const string XAutoFillRatio = "UNC_XAUTO_FILL_RATIO";

        // 统计汇总（传统 UNADD；注册表键名保持不变）
        public const string UnaddHeight = "UNADD_HEIGHT";
        public const string UnaddMmPerGrid = "UNADD_MM_PER_GRID";
        public const string UnaddTextEnabled = "UNADD_TEXT_ENABLED";
        public const string UnaddMTextEnabled = "UNADD_MTEXT_ENABLED";
        public const string UnaddDimensionEnabled = "UNADD_DIMENSION_ENABLED";
        public const string UnaddCableEnabled = "UNADD_CABLE_ENABLED";
        public const string UnaddBridgeEnabled = "UNADD_BRIDGE_ENABLED";
        public const string UnaddConduitEnabled = "UNADD_CONDUIT_ENABLED";

        // 只读核对、图纸定位。均不改写原统计以及 CAD 修改命令的决策。
        public const string TraceDeltaMm = "UNC_TRACE_DELTA_MM";
        public const string TraceCheckRoutes = "UNC_TRACE_CHECK_ROUTES";
        public const string TracePadding = "UNC_TRACE_PADDING";
        public const string LocateCorners = "UNC_LOCATE_CORNERS";
        public const string WorkPadding = "UNC_WORK_PADDING";
        public const string SearchPadding = "UNC_SEARCH_PADDING";

        // 文字样式（所有生成文字共用）
        public const string StyleName = "UNC_STYLE_NAME";
        public const string StyleFont = "UNC_STYLE_FONT";        // TTF 文件名，如 msyh.ttf（微软雅黑）
        public const string StyleBigFont = "UNC_STYLE_BIGFONT";  // SHX 大字体，空=纯 TTF
        public const string StyleWidth = "UNC_STYLE_WIDTH";      // 宽高比

        // 版本更新提示（Bootstrap 已展示过的版本号；空=全新安装）
        public const string UpdateNotesSeenVersion = "UNC_UPDATE_NOTES_SEEN_VERSION";
        // 启动全屏品牌动画（"1"=开启,默认）
        public const string StartupSplashEnabled = "UNC_STARTUP_SPLASH_ENABLED";
        public const string RouteWebEnabled = "UNC_ROUTE_WEB_ENABLED";
        public const string RouteWebPort = "UNC_ROUTE_WEB_PORT";
        // D-081：仅本机用户可配。故意排除在 ConfigShareService 的 public 白名单外。
        internal const string AiEndpoint = "UNC_AI_ENDPOINT";
        internal const string AiModel = "UNC_AI_MODEL";
        internal const string AiCredential = "UNC_AI_CREDENTIAL";
        public const string BundledFab = "UNC_BUNDLED_FAB";
        // 插件窗体主题（"light"=浅色,默认 / "dark"=深色 / "system"=跟随 Windows 应用模式）。
        // 只按窗口合并资源，不写 AutoCAD 的 Application.Current 资源；未知值回落浅色。
        public const string UiTheme = "UNC_UI_THEME";

        // Excel 生成与更新（U1F / U1U；注册表键名保持不变）
        public const string FillExcelPath = "UNC_FILL_EXCEL";    // 机台数据 Excel（用户唯一需要提供的文件）
        public const string FillTableRow = "UNC_FILL_TABLE_ROW"; // Table 起始行（1 基）
        public const string FillClearRows = "UNC_FILL_CLEAR_ROWS"; // 每次先清空的模板数据行数，默认 11
        public const string FillTextHeight = "UNC_FILL_TEXT_HEIGHT"; // 写入单元格文字高度，默认 500
        public const string FillFlexibleConduitMeters =
            "UNC_FILL_FLEXIBLE_CONDUIT_METERS"; // 软管默认长度，单位米
        // 领线长度（U_电缆长度）与图算总长偏差高亮提醒阈值（米），默认 2.0 m。
        public const string CableLengthDiffThresholdMeters = "UNC_CABLE_LENGTH_DIFF_THRESHOLD_M";
        // 电缆业主统一预留（毫米），默认 3000；CABLE_INFO 中标注为「（预留）」。
        public const string FillCableOwnerReserve = "UNC_FILL_CABLE_OWNER_RESERVE_MM";
        public const string FillDeviceColorIndex = "UNC_FILL_DEVICE_COLOR_INDEX";
        public const string FillUpstreamColorIndex = "UNC_FILL_UPSTREAM_COLOR_INDEX";
        public const string FillRecentCatalogItems =
            "UNC_FILL_RECENT_CATALOG_ITEMS"; // 清单选择对话框“最近使用”记忆（仅UI，逗号分隔编码）

        // Downstream 块状态为 socket box 时，额外那一行 4.x 插座盘的额定电流（A，默认 20）
        public const string FillDownstreamSocketAmps = "UNC_FILL_DOWNSTREAM_SOCKET_AMPS";
        // Downstream 块状态为 I-line_Panel 时，额外那一行电盘的额定电流（A，默认 1000）
        public const string FillDownstreamPanelAmps = "UNC_FILL_DOWNSTREAM_PANEL_AMPS";
        // Downstream 自动添加：**独立开关**，与「BOQ 自动填充类别」里的通用类别开关解耦。
        // 这样"只开 Downstream、不开上游"才做得到（用户明确要求）。
        public const string FillDownstreamSocketEnabled = "UNC_FILL_DOWNSTREAM_SOCKET_ENABLED";
        public const string FillDownstreamPanelEnabled = "UNC_FILL_DOWNSTREAM_PANEL_ENABLED";

        // BOQ 自动填充类别开关（U1F/U1U 规划清单行时跳过关闭的类别）
        public const string FillAutofillCable = "UNC_FILL_AUTOFILL_CABLE";       // 电缆
        public const string FillAutofillBreaker = "UNC_FILL_AUTOFILL_BREAKER";   // 断路器
        public const string FillAutofillPanel = "UNC_FILL_AUTOFILL_PANEL";       // 电盘
        public const string FillAutofillFlexibleConduit =
            "UNC_FILL_AUTOFILL_FLEXIBLE_CONDUIT";                                 // 软管
        public const string FillAutofillRigidConduit =
            "UNC_FILL_AUTOFILL_RIGID_CONDUIT";                                    // 线管
        public const string FillAutofillBridge = "UNC_FILL_AUTOFILL_BRIDGE";     // 桥架
        public const string FillAutofillOutletPanel =
            "UNC_FILL_AUTOFILL_OUTLET_PANEL";                                     // 插座盘
        public const string FillAutofillBusPlugBox =
            "UNC_FILL_AUTOFILL_BUS_PLUG_BOX";                                     // 插接箱


        // BOQ 与 DWG 自动输出目录；沿用旧键名以迁移已有用户设置。
        public const string SubmitFolder = "UNC_SUBMIT_FOLDER";  // 自动输出文件夹

        // ---- 2.10.0 输出结构、整机回路校验、可配置预留、日志与操作记录 ----
        // 输出目录结构（"1"=开启，默认开启）：按图纸名建子目录 / BOQ、DWG、PDF 分目录。
        // 整机回路校验：生成 BOQ/DWG 前要求该机台的所有回路都在本次选集中（"1"=开启，默认开启）。
        public const string FillDeviceReserveAutoDetect = "UNC_FILL_DEVICE_RESERVE_AUTO";
        public const string FillSplitMultiLabelLines = "UNC_FILL_SPLIT_MULTI_LABEL_LINES";
        // U1F/U1U 可选地按 U1SET 位置/偏移归位 U1L 毫米标；默认关闭。
        public const string FillCorrectCableLabelPlacement =
            "UNC_FILL_CORRECT_CABLE_LABEL_PLACEMENT";
        // 3.3.0（D-054 特性①）：图层规范自动矫正——U1U/U1F 写入事务里把识别出的
        // 电缆路由/桥架/线管实体移到法定图层 U_CABLE/U_TRAY/U_CONDUIT
        // （"1"=开启，默认开启；关=不矫正、不报告）。
        public const string FillLayerGovernor = "UNC_FILL_LAYER_GOVERNOR";
        public const string XLayoutArrangeMode = "UNC_XLAYOUT_ARRANGE";
        public const string FillRequireAllCircuits = "UNC_FILL_REQUIRE_ALL_CIRCUITS";
        // 电缆盘内/箱内预留（毫米）：I-Line 电盘 3400 / 插座盘 1000 / 母线插接箱 500。
        public const string CableReserveILine = "UNC_CABLE_RESERVE_ILINE_MM";
        public const string CableReserveSocket = "UNC_CABLE_RESERVE_SOCKET_MM";
        public const string CableReserveBusbar = "UNC_CABLE_RESERVE_BUSBAR_MM";
        // 3.6.0（D-057）：制图信息表（图框内小表）六列内容模板。留空 = 不改该格
        //（图框里现有的内容保留，可手工改）；可写固定文本或占位符，例如
        //(楼层)、(U1F创建时间)、(U1U更新时间:yyyy-MM-dd)。默认与 3.5.0 行为一致。
        public const string FillInfoProfession = "UNC_FILL_INFO_PROFESSION";
        public const string FillInfoFloor = "UNC_FILL_INFO_FLOOR";
        public const string FillInfoDrafter = "UNC_FILL_INFO_DRAFTER";
        public const string FillInfoReviewer = "UNC_FILL_INFO_REVIEWER";
        public const string FillInfoDate = "UNC_FILL_INFO_DATE";
        public const string FillInfoVersion = "UNC_FILL_INFO_VERSION";
        // 3.6.0（D-057）：清单（BOQ）工作簿标题三行（A1/A2/A3）模板；留空 = 用模板
        // xlsx 里的文字。占位符：(机台ID) (日期) (时间) (用户)。
        public const string BoqTitleLine1 = "UNC_BOQ_TITLE_1";
        public const string BoqTitleLine2 = "UNC_BOQ_TITLE_2";
        public const string BoqTitleLine3 = "UNC_BOQ_TITLE_3";
        // 3.6.0（D-057）：图框排版（XLAYOUT）参数——图框间距、机台标签字高、
        // 标签离图框的距离（图纸单位），以及是否给重复组、上游冲突及待确认图框画彩色提示框。
        public const string XLayoutSpacing = "UNC_XLAYOUT_SPACING";
        public const string XLayoutLabelTextHeight = "UNC_XLAYOUT_LABEL_HEIGHT";
        public const string XLayoutLabelDistance = "UNC_XLAYOUT_LABEL_DISTANCE";
        // XL-012：标签右边缘与图框左边界的最小水平净距（0 合法）。
        public const string XLayoutLabelGap = "UNC_XLAYOUT_LABEL_GAP";
        public const string XLayoutWarningMarker = "UNC_XLAYOUT_WARNING_MARKER";
        // 3.7.0（D-058）：线路识别的断口容差（图形单位）。U1U 的 3D 预览和连通性
        // 报告里，两端都带毫米标、端点相距不超过该值的线段接成一条路线；
        // 0 = 只用严格容差 1（与 U1LX 相同）。越界或填错回落缺省 50。
        public const string RouteGapTolerance = "UNC_ROUTE_GAP_TOLERANCE";
        // 日志与操作记录（U1SET 可改）：级别 INFO/WARN/ERROR；日志保留天数；操作记录保留月数。
        public const string LogLevel = "UNC_LOG_LEVEL";
        public const string LogRetentionDays = "UNC_LOG_RETENTION_DAYS";
        public const string HistoryRetentionMonths = "UNC_HISTORY_RETENTION_MONTHS";
        // 试用授权防回拨:系统时间水位线(max-seen UTC,yyyyMMddHHmmss)。
        public const string ClockWatermarkUtc = "UNC_CLOCK_WATERMARK";
        // 在线授权账号名（v2）：旧版本此处存的是"授权码"，键名沿用以免升级后丢登录态；
        // 值语义已变为账号名，授权码机制已废弃。
        public const string OnlineAuthorizationCode = "UNC_ONLINE_AUTHORIZATION_CODE";
        // 历史键（**保留，勿删**）：曾是"上次在线验证成功"的宽限水位线。
        // 取消离线支持后代码不再读写它；保留键名只是为了让老版本升级后配置不错乱。
        public const string LicenseLastValidatedUtc = "UNC_LICENSE_LAST_OK";
    }
}
