using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using UserControl = System.Windows.Controls.UserControl;
using Color = System.Windows.Media.Color;

namespace GustavosClothes.App.Views.Controls;

/// <summary>Animated "living" backdrop for the Neon-Glass look: drifting blurred aurora blobs (in XAML)
/// plus a lightweight glow-particle field driven here in code. Purely decorative, no hit-testing.</summary>
public partial class NeonBackground : UserControl
{
    private sealed class P { public double X, Y, VX, VY, R, Phase, Speed; public Ellipse E = null!; }
    private readonly List<P> _p = new();
    private readonly Random _rnd = new();
    private bool _running;
    private static readonly Color[] _cols =
    {
        Color.FromRgb(0xB1,0x4C,0xFF), Color.FromRgb(0xC7,0x7D,0xFF), Color.FromRgb(0xFF,0x5C,0xC8),
        Color.FromRgb(0x4F,0xE0,0xE0), Color.FromRgb(0x7A,0x5C,0xFF),
    };

    public NeonBackground()
    {
        InitializeComponent();
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        SizeChanged += (_, _) => Rebuild();
    }

    private void Start()
    {
        if (_running) return;
        _running = true;
        Rebuild();
        CompositionTarget.Rendering += Tick;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= Tick;
    }

    private void Rebuild()
    {
        if (!_running) return;
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        int target = Math.Clamp((int)(w / 26), 26, 64);
        Particles.Children.Clear();
        _p.Clear();
        for (int i = 0; i < target; i++)
        {
            double r = _rnd.NextDouble() * 12 + 5;
            var col = _cols[_rnd.Next(_cols.Length)];
            var e = new Ellipse
            {
                Width = r * 2, Height = r * 2,
                Fill = new RadialGradientBrush(col, Color.FromArgb(0, col.R, col.G, col.B)),
                Opacity = _rnd.NextDouble() * 0.4 + 0.15,
                IsHitTestVisible = false,
            };
            Particles.Children.Add(e);
            var p = new P
            {
                X = _rnd.NextDouble() * w, Y = _rnd.NextDouble() * h,
                VX = (_rnd.NextDouble() - 0.5) * 0.35, VY = (_rnd.NextDouble() - 0.5) * 0.35,
                R = r, E = e, Phase = _rnd.NextDouble() * 6.28, Speed = _rnd.NextDouble() * 0.02 + 0.006,
            };
            Canvas.SetLeft(e, p.X - r); Canvas.SetTop(e, p.Y - r);
            _p.Add(p);
        }
    }

    private void Tick(object? sender, EventArgs e)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        foreach (var p in _p)
        {
            p.X += p.VX; p.Y += p.VY; p.Phase += p.Speed;
            if (p.X < -40) p.X = w + 40; else if (p.X > w + 40) p.X = -40;
            if (p.Y < -40) p.Y = h + 40; else if (p.Y > h + 40) p.Y = -40;
            Canvas.SetLeft(p.E, p.X - p.R); Canvas.SetTop(p.E, p.Y - p.R);
            p.E.Opacity = 0.15 + (Math.Sin(p.Phase) * 0.5 + 0.5) * 0.4;
        }
    }
}
