using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Metadata;

namespace GoPing.Controls
{
    /// <summary>One slice of the donut: a share of the ring with its own color.</summary>
    public sealed class DonutSegment
    {
        public double Value { get; set; }
        public IBrush Brush { get; set; } = Brushes.Gray;
    }

    /// <summary>
    /// Minimal donut chart: draws a ring of arcs starting at 12 o'clock, clockwise.
    /// Center text is overlaid in XAML on top of the control.
    /// </summary>
    public sealed class DonutChart : global::Avalonia.Controls.Control
    {
        public static readonly StyledProperty<IEnumerable<DonutSegment>> SegmentsProperty =
            AvaloniaProperty.Register<DonutChart, IEnumerable<DonutSegment>>(
                nameof(Segments), Array.Empty<DonutSegment>());

        public static readonly StyledProperty<double> RingThicknessProperty =
            AvaloniaProperty.Register<DonutChart, double>(nameof(RingThickness), 18d);

        public static readonly StyledProperty<IBrush> EmptyBrushProperty =
            AvaloniaProperty.Register<DonutChart, IBrush>(nameof(EmptyBrush), new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x3A)));

        /// <summary>Gap between segments in degrees.</summary>
        public static readonly StyledProperty<double> GapDegreesProperty =
            AvaloniaProperty.Register<DonutChart, double>(nameof(GapDegrees), 3d);

        public IEnumerable<DonutSegment> Segments
        {
            get => GetValue(SegmentsProperty);
            set => SetValue(SegmentsProperty, value);
        }

        public double RingThickness
        {
            get => GetValue(RingThicknessProperty);
            set => SetValue(RingThicknessProperty, value);
        }

        public IBrush EmptyBrush
        {
            get => GetValue(EmptyBrushProperty);
            set => SetValue(EmptyBrushProperty, value);
        }

        public double GapDegrees
        {
            get => GetValue(GapDegreesProperty);
            set => SetValue(GapDegreesProperty, value);
        }

        static DonutChart()
        {
            AffectsRender<DonutChart>(SegmentsProperty, RingThicknessProperty, EmptyBrushProperty, GapDegreesProperty);
        }

        public override void Render(DrawingContext context)
        {
            double min = Math.Min(Bounds.Width, Bounds.Height);
            if (min <= 0) return;
            double radius = min / 2.0 - RingThickness / 2.0;
            if (radius <= 0) return;
            var center = new Point(Bounds.Width / 2.0, Bounds.Height / 2.0);

            List<DonutSegment> segments = new();
            double total = 0;
            foreach (DonutSegment? s in Segments)
            {
                if (s is null || s.Value <= 0) continue;
                segments.Add(s);
                total += s.Value;
            }

            if (total <= 0)
            {
                DrawFullRing(context, center, radius, new Pen(EmptyBrush, RingThickness));
                return;
            }

            double gapDeg = segments.Count > 1 ? Math.Min(GapDegrees, 360.0 / segments.Count / 2.0) : 0;
            double angle = -90; // 12 o'clock
            foreach (DonutSegment s in segments)
            {
                double sweep = 360.0 * s.Value / total;
                // A full-circle arc is degenerate (start == end) — draw a ring instead.
                if (sweep >= 359.9)
                {
                    DrawFullRing(context, center, radius, new Pen(s.Brush, RingThickness));
                }
                else if (sweep > gapDeg * 2)
                {
                    DrawArc(context, center, radius, angle + gapDeg, sweep - gapDeg * 2, new Pen(s.Brush, RingThickness));
                }
                else if (sweep > 0)
                {
                    DrawArc(context, center, radius, angle, sweep, new Pen(s.Brush, RingThickness));
                }
                angle += sweep;
            }
        }

        private static void DrawFullRing(DrawingContext context, Point center, double radius, Pen pen)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
        }

        private static void DrawArc(DrawingContext context, Point center, double radius, double startDeg, double sweepDeg, Pen pen)
        {
            double startRad = startDeg * Math.PI / 180.0;
            double endRad = (startDeg + sweepDeg) * Math.PI / 180.0;
            var start = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
            var end = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));
            bool largeArc = sweepDeg > 180;

            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                ctx.BeginFigure(start, isFilled: false);
                ctx.ArcTo(end, new Size(radius, radius), rotationAngle: 0, isLargeArc: largeArc,
                    sweepDirection: SweepDirection.Clockwise);
                ctx.EndFigure(isClosed: false);
            }

            context.DrawGeometry(null, pen, geometry);
        }
    }
}
