using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>设备变量和任务共享资源共用一个导航入口，保存仍由各自原页面负责。</summary>
    internal sealed class VariableResourcesWorkspace : UserControl
    {
        private readonly Button _variablesButton;
        private readonly Button _resourcesButton;
        private readonly ContentControl _content;

        internal event Action<bool> AreaRequested;

        internal VariableResourcesWorkspace()
        {
            var root = new Grid { Background = new SolidColorBrush(Color.FromRgb(243, 246, 250)) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 8, 14, 4) };
            _variablesButton = MakeButton("设备变量", false);
            _resourcesButton = MakeButton("共享资源", true);
            tabs.Children.Add(_variablesButton);
            tabs.Children.Add(_resourcesButton);
            root.Children.Add(tabs);
            _content = new ContentControl();
            Grid.SetRow(_content, 1);
            root.Children.Add(_content);
            Content = root;
        }

        private Button MakeButton(string label, bool resources)
        {
            var button = new Button { Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 0, 8, 0), MinHeight = 34 };
            button.SetResourceReference(ContentControl.ContentProperty, label);
            button.Click += (sender, args) => AreaRequested?.Invoke(resources);
            return button;
        }

        internal bool ShowingResources { get; private set; }

        /// <summary>调用方先完成未保存编辑检查和页面释放，再移动同一控件实例。</summary>
        internal void Show(bool resources, UserControl page)
        {
            _content.Content = null;
            _content.Content = page != null ? (object)page : new TextBlock
            {
                Text = resources ? "共享资源页面尚未接入。" : "设备变量页面尚未接入。",
                Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap
            };
            ShowingResources = resources;
            _variablesButton.FontWeight = resources ? FontWeights.Normal : FontWeights.SemiBold;
            _resourcesButton.FontWeight = resources ? FontWeights.SemiBold : FontWeights.Normal;
            _variablesButton.Background = resources ? Brushes.White : new SolidColorBrush(Color.FromRgb(222, 239, 255));
            _resourcesButton.Background = resources ? new SolidColorBrush(Color.FromRgb(222, 239, 255)) : Brushes.White;
        }

        /// <summary>任务编辑器切到其他导航页前释放同一实例，避免 WPF 重复父控件。</summary>
        internal void ReleaseTaskPage(UserControl taskPage)
        {
            if (ReferenceEquals(_content.Content, taskPage)) _content.Content = null;
        }
    }
}
