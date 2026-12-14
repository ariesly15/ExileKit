using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ExileKit.Controls
{
    /// <summary>
    /// 带边框流光的 Border，对应 Ant Design 的 BorderBeam（6.4.0+）。
    ///
    /// 不额外插层：直接在 <see cref="Border"/> 自己的 OnRender 里、在底色与描边之上
    /// 画一段沿圆角矩形边框绕行的高亮，因此可以直接把卡片从 Border 换成本类型，
    /// 内容结构不用再包一层 Grid。
    ///
    /// 为什么不用虚线的 DashOffset：闭合路径上线型的虚线在首尾会被渲染器各画一次，
    /// 视觉上多出一截残光；而且虚线段长只能以线宽为单位，拿不到"按像素控制光段长度"。
    /// 这里改成把边框当成一条闭合"赛道"，按弧长取采样点连成折线来画。
    ///
    /// 尾迹用渐变而不是"多层半透明实心线段叠加"：叠加层数少就是三级色阶（看着发糙），
    /// 层数多又太费。渐变是连续函数，一段描边就能得到顺滑的头亮尾淡。
    ///
    /// 渐变必须在**每个直线/圆角分段里各建一条**：线性渐变只在直线段上与弧长同向，
    /// 光段跨过拐角时若仍用一条贯穿的渐变，尾部 alpha 会与弧长错位（表现为光段尾部
    /// 突然起跳、长度看起来忽长忽短）。分段后每段用自己的端点做渐变轴，衔接处共享
    /// 同一个 alpha 函数，因此过渡是连续的。
    ///
    /// 动画只在 <see cref="BeamActive"/> 为 true 时运行，未改动的卡片零开销。
    /// 不依赖 Windows「显示动画」全局开关：远程会话/低配机器常自动关掉该开关，
    /// 若依赖它会导致流光在远程桌面里静止不动。
    /// </summary>
    public class BeamBorder : Border
    {
        /// <summary>是否播放流光（= 此项有未应用的改动）。</summary>
        public static readonly DependencyProperty BeamActiveProperty =
            DependencyProperty.Register(nameof(BeamActive), typeof(bool), typeof(BeamBorder),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender,
                    OnBeamActiveChanged));

        /// <summary>流光颜色，通常取当前主题主色。</summary>
        public static readonly DependencyProperty BeamBrushProperty =
            DependencyProperty.Register(nameof(BeamBrush), typeof(Brush), typeof(BeamBorder),
                new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>流光线宽（px）。默认略粗于 1px 描边，压在描边上才看得见。</summary>
        public static readonly DependencyProperty BeamThicknessProperty =
            DependencyProperty.Register(nameof(BeamThickness), typeof(double), typeof(BeamBorder),
                new FrameworkPropertyMetadata(1.4, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>流光绕行一圈所需时间（秒）。</summary>
        public static readonly DependencyProperty BeamDurationProperty =
            DependencyProperty.Register(nameof(BeamDuration), typeof(double), typeof(BeamBorder),
                new FrameworkPropertyMetadata(3.6, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>0~1 的循环相位，由内部动画驱动，不对外暴露。</summary>
        private static readonly DependencyProperty PhaseProperty =
            DependencyProperty.Register("Phase", typeof(double), typeof(BeamBorder),
                new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        public bool BeamActive
        {
            get => (bool)GetValue(BeamActiveProperty);
            set => SetValue(BeamActiveProperty, value);
        }

        public Brush BeamBrush
        {
            get => (Brush)GetValue(BeamBrushProperty);
            set => SetValue(BeamBrushProperty, value);
        }

        public double BeamThickness
        {
            get => (double)GetValue(BeamThicknessProperty);
            set => SetValue(BeamThicknessProperty, value);
        }

        public double BeamDuration
        {
            get => (double)GetValue(BeamDurationProperty);
            set => SetValue(BeamDurationProperty, value);
        }

        public BeamBorder()
        {
            Loaded += (_, __) => SyncAnimation();
            Unloaded += (_, __) => StopAnimation();
        }

        private static void OnBeamActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((BeamBorder)d).SyncAnimation();

        private bool _running;

        private void SyncAnimation()
        {
            // 未改动 / 未上树 → 停掉时钟，不留后台刷新。
            // 注意：不再看 SystemParameters.ClientAreaAnimation（Windows「显示动画」开关）。
            // 该开关在远程会话 / 低配机器上常被系统自动关掉，而本流光只在卡片有未应用改动
            // 时才跑、是局部低频反馈，不该被全局动画设置一刀切停掉（否则用户会以为坏了）。
            if (!BeamActive || !IsLoaded)
            {
                StopAnimation();
                return;
            }
            if (_running) return;

            var anim = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(Math.Max(0.5, BeamDuration)))
            {
                RepeatBehavior = RepeatBehavior.Forever,
            };
            _running = true;
            BeginAnimation(PhaseProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }

        private void StopAnimation()
        {
            if (!_running) return;
            _running = false;
            BeginAnimation(PhaseProperty, null);   // 移除时钟后 DP 回落到默认值 0
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);   // 先画底色与描边，流光压在其上

            if (!BeamActive) return;

            double w = ActualWidth, h = ActualHeight;
            double t = Math.Max(1, BeamThickness);
            if (w <= t * 2 || h <= t * 2) return;

            double r = Math.Max(0, Math.Min(
                Math.Min(CornerRadius.TopLeft, CornerRadius.BottomRight),
                Math.Min(w, h) / 2));

            // 描边中心线：四周各留半个线宽，避免被父容器裁掉
            double bw = w - t, bh = h - t, ox = t / 2, oy = t / 2;

            // 赛道长度：2(W+H) - 8r + 2πr（两段长边 + 两段短边 + 四个 1/4 圆弧）
            double total = 2 * (bw + bh) - 8 * r + 2 * Math.PI * r;
            if (total <= 0) return;

            double beamLen = Math.Clamp(total * 0.11, 44, 120);
            double headS = CurrentPhase * total;      // 光段头部（弧长）
            double tailS = headS - beamLen;           // 光段尾部（弧长）

            var color = (BeamBrush as SolidColorBrush)?.Color ?? Colors.White;
            var geo = new Geo(bw, bh, r, ox, oy, total);

            // 1) 极淡的内发光：只加一点点体积感，不做重光晕
            StrokeBeam(dc, color, t * 1.7, tailS, beamLen, geo, p => BodyAlpha(p) * 0.13);

            // 2) 主体：渐变描边，尾部透明 → 头部满色
            StrokeBeam(dc, color, t, tailS, beamLen, geo, BodyAlpha);

            // 3) 末尾一点点提亮（15% 白），只是为了头部不"死平"，
            //    早期版本提到 42% 会在末端形成一段发白的块，看上去像两截拼接。
            StrokeBeam(dc, Lighten(color, 0.15), t, tailS + beamLen * 0.86, beamLen * 0.14, geo,
                       p => HeadAlpha(p));
        }

        /// <summary>主体 alpha 曲线（0 = 尾部，1 = 头部）。</summary>
        private static double BodyAlpha(double p)
        {
            if (p <= 0) return 0;
            if (p < 0.18) return p / 0.18 * 0.50;
            if (p < 0.55) return 0.50 + (p - 0.18) / 0.37 * 0.38;
            if (p < 1.0) return 0.88 + (p - 0.55) / 0.45 * 0.12;
            return 1.0;
        }

        private static double HeadAlpha(double p)
        {
            if (p <= 0) return 0;
            if (p >= 1) return 0.92;
            return p * 0.92;
        }

        /// <summary>
        /// 把一个弧长区间拆成若干"同一段直线/圆角"的小片分别描边：
        /// 每片的渐变轴用该片自己的两个端点，alpha 由全局曲线给出，因此接缝是连续的。
        /// </summary>
        private static void StrokeBeam(DrawingContext dc, Color color, double thickness,
                                       double fromS, double len, Geo g, Func<double, double> alpha)
        {
            if (len <= 0.5) return;

            double s = fromS;
            double endS = fromS + len;
            for (int guard = 0; guard < 12 && s < endS - 0.01; guard++)
            {
                double mod = Mod(s, g.Total);
                double segEnd = g.NextBoundary(mod);
                double pieceEnd = Math.Min(endS, s + Math.Max(0.01, segEnd - mod));

                bool last = pieceEnd >= endS - 0.01;
                // 非末片向外多伸半根线宽，用圆头盖住转角处的缺口（alpha 几乎相同，看不出来）
                double drawEnd = last ? pieceEnd : Math.Min(endS, pieceEnd + thickness * 0.5);
                double drawStart = s;

                double f0 = Math.Max(0, (drawStart - fromS) / len);
                double f1 = Math.Min(1, (drawEnd - fromS) / len);

                var p0 = g.PointAt(drawStart);
                var p1 = g.PointAt(drawEnd);
                var brush = Gradient(color, p0, p1, alpha(f0), alpha(f1));
                if (brush == null) return;

                var pen = new Pen(brush, thickness)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                };
                dc.DrawGeometry(null, pen, g.Arc(drawStart, drawEnd - drawStart));
                s = pieceEnd;
            }
        }

        private static Brush Gradient(Color c, Point from, Point to, double a0, double a1)
        {
            if ((to - from).Length < 0.01)
            {
                var solid = new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(a1, 0, 1) * 255), c.R, c.G, c.B));
                solid.Freeze();
                return solid;
            }
            var g = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = from,
                EndPoint = to,
            };
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(Math.Clamp(a0, 0, 1) * 255), c.R, c.G, c.B), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(Math.Clamp(a1, 0, 1) * 255), c.R, c.G, c.B), 1));
            g.Freeze();
            return g;
        }

        private static Color Lighten(Color c, double k) => Color.FromRgb(
            (byte)(c.R + (255 - c.R) * k),
            (byte)(c.G + (255 - c.G) * k),
            (byte)(c.B + (255 - c.B) * k));

        private static double Mod(double s, double total)
        {
            s %= total;
            return s < 0 ? s + total : s;
        }

        /// <summary>圆角矩形的几何计算：弧长 ↔ 坐标、分段边界、折线取样。</summary>
        private readonly struct Geo
        {
            public readonly double Bw, Bh, R, Ox, Oy, Total;
            private readonly double[] _bounds;

            public Geo(double bw, double bh, double r, double ox, double oy, double total)
            {
                Bw = bw; Bh = bh; R = r; Ox = ox; Oy = oy; Total = total;

                double arc = Math.PI * r / 2;
                double ls = Math.Max(0, bw - 2 * r);
                double ss = Math.Max(0, bh - 2 * r);
                _bounds = new double[9];
                _bounds[1] = ls;
                _bounds[2] = _bounds[1] + arc;
                _bounds[3] = _bounds[2] + ss;
                _bounds[4] = _bounds[3] + arc;
                _bounds[5] = _bounds[4] + ls;
                _bounds[6] = _bounds[5] + arc;
                _bounds[7] = _bounds[6] + ss;
                _bounds[8] = _bounds[7] + arc;
            }

            /// <summary>返回下一个分段边界的绝对弧长（未取模坐标）。</summary>
            public double NextBoundary(double mod)
            {
                for (int i = 1; i < _bounds.Length; i++)
                    if (_bounds[i] > mod + 1e-6) return _bounds[i];
                return Total;
            }

            public Point PointAt(double s)
            {
                double v = Mod(s, Total);
                double arc = Math.PI * R / 2;
                double ls = Math.Max(0, Bw - 2 * R);
                double ss = Math.Max(0, Bh - 2 * R);
                double seg;
                Point p;

                if (v <= (seg = ls)) p = new Point(R + v, 0);
                else if ((v -= seg) <= (seg = arc)) p = OnCorner(Bw - R, R, -Math.PI / 2, v);
                else if ((v -= seg) <= (seg = ss)) p = new Point(Bw, R + v);
                else if ((v -= seg) <= (seg = arc)) p = OnCorner(Bw - R, Bh - R, 0, v);
                else if ((v -= seg) <= (seg = ls)) p = new Point(Bw - R - v, Bh);
                else if ((v -= seg) <= (seg = arc)) p = OnCorner(R, Bh - R, Math.PI / 2, v);
                else if ((v -= seg) <= (seg = ss)) p = new Point(0, Bh - R - v);
                else
                {
                    v -= seg;
                    p = OnCorner(R, R, Math.PI, v);
                }

                p.Offset(Ox, Oy);
                return p;
            }

            private Point OnCorner(double cx, double cy, double start, double s)
            {
                double a = start + s / Math.Max(1e-6, R);
                return new Point(cx + R * Math.Cos(a), cy + R * Math.Sin(a));
            }

            /// <summary>取弧长区间上的折线，0.8px 一个采样点，圆角处不会看出棱。</summary>
            public Geometry Arc(double from, double len)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    int steps = (int)Math.Ceiling(len / 0.8);
                    if (steps < 10) steps = 10;
                    if (steps > 320) steps = 320;
                    var p0 = PointAt(from);
                    ctx.BeginFigure(p0, false, false);
                    for (int i = 1; i <= steps; i++)
                        ctx.LineTo(PointAt(from + len * i / steps), true, false);
                }
                geo.Freeze();
                return geo;
            }
        }

        private double CurrentPhase
        {
            get
            {
                // 动画未运行时 DP 停在 0，直接画会卡在角上；给个固定相位让光段落在边上
                if (!_running) return 0.30;
                return (double)GetValue(PhaseProperty);
            }
        }
    }
}
