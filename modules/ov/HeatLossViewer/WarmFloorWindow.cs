using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BotPlus.Shared;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Ellipse = System.Windows.Shapes.Ellipse;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;
using Window = System.Windows.Window;

namespace HeatLossViewer;

internal sealed record WarmFloorPipeType(PipeType Type, IReadOnlyList<double> Diameters)
{
    public string Name => Type.Name;
}

internal sealed record WarmFloorRequest(PipeType Type, PipingSystemType System, double Diameter, double Elevation, UV[] Route, double Length);

internal static class WarmFloorWindow
{
    sealed record SizeOption(double Value)
    {
        public string Label => $"Ø {WarmFloorCommand.ToMm(Value):0.##} мм";
    }

    internal static WarmFloorRequest? Show(IntPtr owner, WarmFloorArea area, string level, WarmFloorPipeType[] types,
        PipingSystemType[] systems, double minimum)
    {
        var window = new Window { Title = "Менеджер тёплых полов", Width = 820, Height = 575, MinWidth = 720, MinHeight = 445,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        new WindowInteropHelper(window) { Owner = owner };
        BotPlusTheme.Apply(window);
        var root = new DockPanel { Margin = new Thickness(14) };
        window.Content = root;
        var controls = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Width = 245 };
        DockPanel.SetDock(controls, Dock.Left);
        root.Children.Add(controls);

        T Field<T>(string label, T control) where T : FrameworkElement
        {
            controls.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 5, 0, 3), TextWrapping = TextWrapping.Wrap });
            controls.Children.Add(control);
            return control;
        }
        var pipeType = Field("Тип трубы", new ComboBox { ItemsSource = types, DisplayMemberPath = nameof(WarmFloorPipeType.Name), SelectedIndex = 0 });
        var system = Field("Тип системы отопления", new ComboBox { ItemsSource = systems, DisplayMemberPath = nameof(PipingSystemType.Name), SelectedIndex = 0 });
        var diameter = Field("Номинальный диаметр", new ComboBox { DisplayMemberPath = nameof(SizeOption.Label) });
        var step = Field("Шаг между осями, мм", new TextBox { Text = "150" });
        var inset = Field("Отступ до оси трубы, мм", new TextBox { Text = "100" });
        var elevation = Field($"Смещение от уровня «{level}», мм", new TextBox { Text = "0" });
        controls.Children.Add(new TextBlock { Text = area.IsRoom
                ? "Раскладка строится в прямоугольной части помещения. На схеме видны границы помещения и рабочая зона."
                : "Вход и выход контура остаются свободными.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });

        var right = new DockPanel();
        root.Children.Add(right);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(status, Dock.Top);
        right.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        right.Children.Add(buttons);
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var create = new Button { Content = "Создать контур", IsDefault = true, IsEnabled = false };
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        var preview = new Canvas().Themed(Panel.BackgroundProperty, "BP.Input");
        right.Children.Add(preview);

        WarmFloorRequest? request = null;
        WarmFloorArea.Rectangle? working = null;
        void Draw()
        {
            preview.Children.Clear();
            if (preview.ActualWidth <= 24 || preview.ActualHeight <= 24) return;
            var bounds = area.Bounds;
            double scale = Math.Min((preview.ActualWidth - 24) / Math.Max(bounds.Width, minimum),
                (preview.ActualHeight - 24) / Math.Max(bounds.Height, minimum));
            Point Map(UV point) => new((preview.ActualWidth - bounds.Width * scale) / 2 + (point.U - bounds.Left) * scale,
                (preview.ActualHeight - bounds.Height * scale) / 2 + (bounds.Top - point.V) * scale);
            void Line(IEnumerable<UV> points, string color, double width)
            {
                var line = new Polyline { Points = new PointCollection(points.Select(Map)), StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round };
                line.SetResourceReference(Shape.StrokeProperty, color);
                preview.Children.Add(line);
            }
            foreach (var loop in area.Outline) Line(loop, "BP.Muted", 1);
            if (working != null) Line(working.Corners, "BP.Border", 1);
            if (request == null) return;
            Line(request.Route, "BP.Accent", 2);
            foreach (var endpoint in new[] { request.Route[0], request.Route[^1] })
            {
                var marker = new Ellipse { Width = 7, Height = 7 }.Themed(Shape.FillProperty, "BP.Accent");
                var point = Map(endpoint);
                Canvas.SetLeft(marker, point.X - 3.5);
                Canvas.SetTop(marker, point.Y - 3.5);
                preview.Children.Add(marker);
            }
        }

        static double Read(TextBox box, string name)
        {
            if (!double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !double.IsFinite(value) || Math.Abs(value) > 100_000)
                throw new InvalidOperationException($"Введите допустимое значение поля «{name}» в миллиметрах.");
            return WarmFloorCommand.Mm(value);
        }

        void Refresh()
        {
            request = null;
            working = null;
            try
            {
                if (pipeType.SelectedItem is not WarmFloorPipeType type || diameter.SelectedItem is not SizeOption size ||
                    system.SelectedItem is not PipingSystemType selectedSystem)
                    throw new InvalidOperationException("Выберите тип трубы, диаметр и систему.");
                double spacing = Read(step, "Шаг"), margin = Read(inset, "Отступ"), offset = Read(elevation, "Смещение");
                if (margin < 0) throw new InvalidOperationException("Отступ должен быть неотрицательным.");
                if (spacing <= size.Value) throw new InvalidOperationException("Шаг должен быть больше диаметра.");
                var layout = area.Layout(spacing, margin, minimum);
                request = new WarmFloorRequest(type.Type, selectedSystem, size.Value, offset, layout.Points, layout.Length);
                working = layout.Working;
                status.Text = $"Проходов: {layout.Points.Length / 2}. Длина осевой раскладки: {WarmFloorCommand.Meters(layout.Length):0.00} м.";
            }
            catch (Exception error) { status.Text = error.Message; }
            create.IsEnabled = request != null;
            Draw();
        }
        void SelectDiameters()
        {
            if (pipeType.SelectedItem is not WarmFloorPipeType type) return;
            var choices = type.Diameters.Select(value => new SizeOption(value)).ToArray();
            var previous = (diameter.SelectedItem as SizeOption)?.Value ?? WarmFloorCommand.Mm(16);
            diameter.ItemsSource = choices;
            diameter.SelectedItem = choices.MinBy(item => Math.Abs(item.Value - previous));
        }
        preview.SizeChanged += (_, _) => Draw();
        pipeType.SelectionChanged += (_, _) => SelectDiameters();
        system.SelectionChanged += (_, _) => Refresh();
        diameter.SelectionChanged += (_, _) => Refresh();
        foreach (var box in new[] { step, inset, elevation }) box.TextChanged += (_, _) => Refresh();
        create.Click += (_, _) => { if (request != null) window.DialogResult = true; };
        SelectDiameters();
        return window.ShowDialog() == true ? request : null;
    }
}
