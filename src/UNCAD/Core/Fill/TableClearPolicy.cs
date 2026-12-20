using System;

namespace UNCAD.Core.Fill
{
    public static class TableClearPolicy
    {
        public const int DefaultRows = 11;

        public static int ResolveRows(int availableRows, int configuredRows)
        {
            if (availableRows <= 0) return 0;
            return Math.Min(availableRows, Math.Max(1, configuredRows));
        }

        public static bool CanFit(int selectedRows, int rowsToClear)
            => selectedRows >= 0 && selectedRows <= rowsToClear;

        /// <summary>只统计写表器会清理的六列和配置行范围，包含未能映射到清单的旧手填内容。</summary>
        internal static int CountOccupiedRows(int start, int rowCount, int configuredRows,
            Func<int, int, string> readCell)
        {
            if (start < 0 || start >= rowCount) return 0;
            int end = start + ResolveRows(rowCount - start, configuredRows);
            int occupied = 0;
            for (int row = start; row < end; row++)
                for (int column = 0; column <= 5; column++)
                    if (!string.IsNullOrWhiteSpace(readCell(row, column)))
                    {
                        occupied++;
                        break;
                    }
            return occupied;
        }
    }
}
