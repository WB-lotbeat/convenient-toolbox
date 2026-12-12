using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ConvenientToolbox.UI2.Views
{
    /// <summary>
    /// 占位页：功能已规划、界面未接数据时用它。
    /// 直接展示该功能的“步骤流”，让用户知道这个功能将来怎么走，而不是一句“开发中”。
    /// </summary>
    public class PlaceholderView : UserControl
    {
        public PlaceholderView(string title, string desc, string[] steps)
        {
            Margin = new Thickness(0);

            var root = new Grid();

            var card = new ContentControl();
            card.SetResourceReference(StyleProperty, "GlassCard");
            card.Padding = new Thickness(40, 34, 40, 34);
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.VerticalAlignment = VerticalAlignment.Top;

            var stack = new StackPanel();

            var h = new TextBlock { Text = title };
            h.SetResourceReference(StyleProperty, "Display");
            stack.Children.Add(h);

            var d = new TextBlock { Text = desc, Margin = new Thickness(0, 6, 0, 0) };
            d.SetResourceReference(StyleProperty, "Sub");
            stack.Children.Add(d);

            var stepsPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 22, 0, 0) };
            for (int i = 0; i < steps.Length; i++)
            {
                if (i > 0)
                {
                    var line = new Border
                    {
                        Width = 28,
                        Height = 1,
                        Margin = new Thickness(10, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    line.SetResourceReference(BackgroundProperty, "GlassDivider");
                    stepsPanel.Children.Add(line);
                }

                var chip = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(14, 8, 14, 8),
                    BorderThickness = new Thickness(1)
                };
                chip.SetResourceReference(BackgroundProperty, "GlassFillSoft");
                chip.SetResourceReference(BorderBrushProperty, "GlassStroke");

                var text = new TextBlock
                {
                    Text = (i + 1) + "　" + steps[i],
                    FontSize = 11.5
                };
                text.SetResourceReference(ForegroundProperty, "Ink2");

                chip.Child = text;
                stepsPanel.Children.Add(chip);
            }

            stack.Children.Add(stepsPanel);
            card.Content = stack;
            root.Children.Add(card);

            Content = root;
        }
    }
}