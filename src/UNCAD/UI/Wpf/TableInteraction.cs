using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace UNCAD.UI
{
    /// <summary>
    /// 工程表格统一交互内核（UX-006）：按 DataGrid 列的 Binding 路径读取单元格文本，
    /// 提供“搜索匹配”“仅异常筛选”共用的行级匹配，以及复制到 Excel 的 TSV 生成。
    /// 只读枚举可见行，不修改 ItemsSource、不改变业务/事务写入范围；模板列（无 Binding）
    /// 不参与搜索与复制，避免把复选框等控件文本混入。
    /// </summary>
    internal static class TableInteraction
    {
        /// <summary>行内所有可绑定列的文本（按列顺序，未格式化）。</summary>
        internal static List<string> RowValues(DataGrid grid, object row)
        {
            var values = new List<string>();
            if (grid == null || row == null) return values;
            foreach (DataGridColumn column in grid.Columns)
            {
                string path = BindingPath(column);
                if (path.Length == 0) continue;
                object value = ResolvePath(row, path);
                values.Add(value == null ? "" : Convert.ToString(value,
                    CultureInfo.InvariantCulture) ?? "");
            }
            return values;
        }

        /// <summary>搜索：查询按空白/逗号拆词，全部命中任一列文本（不区分大小写）。</summary>
        internal static bool RowMatches(DataGrid grid, object row, string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            if (row == null) return false;
            return MatchesAll(SearchText(grid, row), Terms(query));
        }

        internal static string[] Terms(string query)
            => (query ?? "").Trim().Split(new[] { ' ', '\t', '，', ',' },
                StringSplitOptions.RemoveEmptyEntries);

        internal static string SearchText(DataGrid grid, object row)
        {
            string haystack = string.Join("\u001f", RowValues(grid, row));
            return haystack.Length == 0 ? Convert.ToString(row) ?? "" : haystack;
        }

        internal static bool MatchesAll(string haystack, string[] terms)
        {
            foreach (string term in terms)
                if (haystack.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            return true;
        }

        /// <summary>
        /// 复制为 Excel 可直接粘贴的 TSV：首行表头 + 可见行；单元格内制表符/换行替换为空格，
        /// 避免粘贴时行/列错位。没有可绑定列时返回空字符串。
        /// </summary>
        internal static string BuildTsv(DataGrid grid, IEnumerable rows)
        {
            if (grid == null) return "";
            var columns = grid.Columns
                .Select(column => new { Column = column, Path = BindingPath(column) })
                .Where(item => item.Path.Length > 0)
                .ToList();
            if (columns.Count == 0) return "";
            var text = new StringBuilder();
            text.Append(string.Join("\t", columns.Select(item =>
                Escape(Convert.ToString(item.Column.Header, CultureInfo.InvariantCulture)))));
            text.Append("\r\n");
            if (rows != null)
            {
                foreach (object row in rows)
                {
                    if (row == null) continue;
                    var cells = new List<string>(columns.Count);
                    foreach (var item in columns)
                    {
                        object value = ResolvePath(row, item.Path);
                        cells.Add(Escape(value == null ? "" : Convert.ToString(value,
                            CultureInfo.InvariantCulture) ?? ""));
                    }
                    text.Append(string.Join("\t", cells)).Append("\r\n");
                }
            }
            return text.ToString();
        }

        /// <summary>复制文本到剪贴板；失败返回中文原因（不抛出，不影响命令/窗口）。</summary>
        internal static bool TryCopyToClipboard(string text, out string error)
        {
            try
            {
                if (string.IsNullOrEmpty(text))
                {
                    error = "没有可复制的内容。";
                    return false;
                }
                Clipboard.SetText(text);
                error = "";
                return true;
            }
            catch (Exception ex)
            {
                error = "复制失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 结果窗通用键盘快捷键：Ctrl+F 聚焦搜索框；Ctrl+C 在非文本输入区复制当前页。
        /// 返回是否已处理（调用方据此设置 e.Handled）。
        /// </summary>
        internal static bool TryHandleShortcut(KeyEventArgs e, TextBox searchBox, Action copy)
        {
            if (e == null || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return false;
            if (e.Key == Key.F)
            {
                searchBox?.Focus();
                searchBox?.SelectAll();
                return true;
            }
            if (e.Key == Key.C)
            {
                if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
                    return false;
                copy?.Invoke();
                return true;
            }
            return false;
        }

        /// <summary>列的可绑定路径；非文本列（模板/复选框）返回空。</summary>
        internal static string BindingPath(DataGridColumn column)
        {
            if (column is DataGridBoundColumn bound
                && bound.Binding is Binding binding
                && binding.Path != null)
                return binding.Path.Path ?? "";
            return "";
        }

        /// <summary>解析“A.B[0].C”形式的绑定路径；解析不到返回 null。</summary>
        internal static object ResolvePath(object row, string path)
        {
            object current = row;
            if (current == null || string.IsNullOrWhiteSpace(path)) return null;
            foreach (string rawSegment in path.Split('.'))
            {
                string segment = rawSegment.Trim();
                if (segment.Length == 0) continue;
                if (current == null) return null;
                int bracket = segment.IndexOf('[');
                string member = bracket >= 0 ? segment.Substring(0, bracket) : segment;
                if (member.Length > 0)
                {
                    PropertyInfo property = current.GetType().GetProperty(member,
                        BindingFlags.Public | BindingFlags.Instance
                        | BindingFlags.IgnoreCase);
                    if (property == null) return null;
                    try { current = property.GetValue(current, null); }
                    catch { return null; }
                }
                string rest = bracket >= 0 ? segment.Substring(bracket) : "";
                while (rest.StartsWith("[", StringComparison.Ordinal))
                {
                    int end = rest.IndexOf(']');
                    if (end < 0) return null;
                    string key = rest.Substring(1, end - 1).Trim();
                    rest = rest.Substring(end + 1);
                    if (current == null) return null;
                    if (current is IList list)
                    {
                        if (!int.TryParse(key, NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out int index)
                            || index < 0 || index >= list.Count)
                            return null;
                        current = list[index];
                    }
                    else if (current is IDictionary dictionary && dictionary.Contains(key))
                    {
                        current = dictionary[key];
                    }
                    else
                    {
                        return null;
                    }
                }
            }
            return current;
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
        }
    }
}
