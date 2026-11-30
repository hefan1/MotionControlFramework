using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.TaskEngine.Definitions;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        /// <summary>根据当前筛选结果的文字宽度分配任务库列；窗口变化由星号列自动重新分配。</summary>
        private void AdjustLibraryColumns(IReadOnlyList<TaskLibraryRow> rows)
        {
            var widths = new double[TasksGrid.Columns.Count];
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var normal = new Typeface(TasksGrid.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var header = new Typeface(TasksGrid.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            for (int index = 0; index < widths.Length; index++)
                widths[index] = MeasureLibraryText(TasksGrid.Columns[index].Header?.ToString(), header, dpi);
            foreach (TaskLibraryRow row in rows)
            {
                int stepCount = row.Definition.Root is SequenceNode sequence ? sequence.Children?.Count ?? 0 : 1;
                string[] values = { row.Definition.Name, row.Definition.TaskId, row.FileName, row.DraftState,
                    stepCount.ToString(CultureInfo.CurrentCulture) };
                for (int index = 0; index < widths.Length; index++)
                    widths[index] = Math.Max(widths[index], MeasureLibraryText(values[index], normal, dpi));
            }
            for (int index = 0; index < widths.Length; index++)
            {
                // 两侧留出与表头和单元格一致的文字间距，窄窗口由各列最小宽度保留水平滚动。
                TasksGrid.Columns[index].Width = new DataGridLength(widths[index] + 18, DataGridLengthUnitType.Star);
            }
        }

        /// <summary>按界面字体、字号及当前 DPI 测量文字，不依赖设备名称或固定列比例。</summary>
        private static double MeasureLibraryText(string value, Typeface typeface, double dpi)
        {
            if (string.IsNullOrEmpty(value)) return 0;
            return new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, 12, Brushes.Black, dpi).WidthIncludingTrailingWhitespace;
        }
    }
}
