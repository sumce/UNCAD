namespace UNCAD.Core.Dwg
{
    /// <summary>
    /// XLAYOUT 托管辅助实体的身份常量（XData）。行首、列头与排版提示框都挂在
    /// RegApp <see cref="ApplicationName"/> 下，用 Kind 区分；采集器据此把托管
    /// 实体排除在普通图元之外，避免它们被当作图框内容随框移动或重复生成。
    /// 旧版本生成的无 XData 文字/黄线仍然不是托管实体，不得按颜色或文字盲删。
    /// </summary>
    public static class XLayoutManagedEntity
    {
        /// <summary>托管辅助实体共用的 XData RegApp 名称。</summary>
        public const string ApplicationName = "UNCAD_XLAYOUT";
        /// <summary>三色提示框（四段 LINE）。保留旧标识以便清理历史黄框。</summary>
        public const string DuplicateMarkerKind = "DUPLICATE_CIRCUIT";
        /// <summary>行首机台/上游标签（DBText）。</summary>
        public const string RowLabelKind = "ROW_LABEL";
        /// <summary>留在旧排版位置的行首文字，记录原行归属和首框左上角。</summary>
        public const string RowLabelHistoryKind = "ROW_LABEL_HISTORY";
        /// <summary>XY 排版的上游列头，按所在列的图框句柄管理，不保留历史列头。</summary>
        public const string ColumnLabelKind = "COLUMN_LABEL";
        /// <summary>托管实体内多个图框句柄的分隔符（XData ASCII 字符串）。</summary>
        public const char HandleSeparator = ';';

        public static bool IsKnownKind(string kind)
            => string.Equals(kind, DuplicateMarkerKind, System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, RowLabelKind, System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, ColumnLabelKind, System.StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, RowLabelHistoryKind, System.StringComparison.OrdinalIgnoreCase);
    }
}
