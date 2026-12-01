using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MotionControl.Host.Wpf.Operation
{
    internal enum VariableResourcesArea { Variables, Resources, MaterialPositions }

    /// <summary>设备变量和任务共享资源共用一个导航入口，保存仍由各自原页面负责。</summary>
    internal sealed class VariableResourcesWorkspace : UserControl
    {
        private readonly Button _variablesButton;
        private readonly Button _resourcesButton;
        private readonly Button _materialsButton;
        private readonly ContentControl _content;

        internal event Action<VariableResourcesArea> AreaRequested;

        internal VariableResourcesWorkspace()
        {
            var root = new Grid { Background = new SolidColorBrush(Color.FromRgb(243, 246, 250)) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var tabBorder = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(213, 226, 239)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Margin = new Thickness(14, 0, 14, 10)
            };
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            _variablesButton = MakeButton("设备变量", VariableResourcesArea.Variables);
            _resourcesButton = MakeButton("共享资源", VariableResourcesArea.Resources);
            _materialsButton = MakeButton("物料位置", VariableResourcesArea.MaterialPositions);
            tabs.Children.Add(_variablesButton);
            tabs.Children.Add(_resourcesButton);
            tabs.Children.Add(_materialsButton);
            tabBorder.Child = tabs;
            root.Children.Add(tabBorder);
            _content = new ContentControl();
            Grid.SetRow(_content, 1);
            root.Children.Add(_content);
            Content = root;
        }

        private Button MakeButton(string label, VariableResourcesArea area)
        {
            var button = new Button { Padding = new Thickness(16, 8, 16, 8),
                Margin = new Thickness(0, 0, 4, 0), MinHeight = 35,
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.FromRgb(70, 98, 127)) };
            button.SetResourceReference(ContentControl.ContentProperty, label);
            button.Click += (sender, args) => AreaRequested?.Invoke(area);
            return button;
        }

        internal bool ShowingResources { get; private set; }
        internal bool ShowingMaterialPositions { get; private set; }

        /// <summary>调用方先完成未保存编辑检查和页面释放，再移动同一控件实例。</summary>
        internal void Show(VariableResourcesArea area, UserControl page)
        {
            _content.Content = null;
            _content.Content = page != null ? (object)page : new TextBlock
            {
                Text = area == VariableResourcesArea.Resources ? "共享资源页面尚未接入。"
                    : area == VariableResourcesArea.MaterialPositions ? "物料位置页面尚未接入。" : "设备变量页面尚未接入。",
                Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap
            };
            ShowingResources = area == VariableResourcesArea.Resources;
            ShowingMaterialPositions = area == VariableResourcesArea.MaterialPositions;
            Select(_variablesButton, area == VariableResourcesArea.Variables);
            Select(_resourcesButton, area == VariableResourcesArea.Resources);
            Select(_materialsButton, area == VariableResourcesArea.MaterialPositions);
        }

        private static void Select(Button button, bool selected)
        {
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Background = selected ? new SolidColorBrush(Color.FromRgb(230, 241, 253)) : Brushes.Transparent;
            button.BorderBrush = selected ? new SolidColorBrush(Color.FromRgb(190, 215, 241)) : Brushes.Transparent;
            button.Foreground = selected ? new SolidColorBrush(Color.FromRgb(23, 103, 180))
                : new SolidColorBrush(Color.FromRgb(70, 98, 127));
        }

        /// <summary>任务编辑器切到其他导航页前释放同一实例，避免 WPF 重复父控件。</summary>
        internal void ReleaseTaskPage(UserControl taskPage)
        {
            if (ReferenceEquals(_content.Content, taskPage)) _content.Content = null;
        }
    }
}
