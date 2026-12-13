namespace Coolant.UI;

/// <summary>
/// Panel pintado a mano con doble búfer. Dibuja en píxeles lógicos (96 ppp; el escalado a la pantalla lo pone
/// la transformación) y, mientras pinta, registra zonas clicables o arrastrables con <see cref="Hit"/>.
/// </summary>
internal sealed class DrawnPanel : Control
{
    private readonly Action<Graphics, RectangleF, DrawnPanel> _paint;
    private readonly List<(RectangleF Area, Action? Click, Action<PointF>? Drag)> _hits = new();
    private Action<PointF>? _dragging;
    private Action? _dragEnd;

    /// <summary>Rueda del ratón (delta de Windows: 120 por muesca). Solo la usan las páginas que se desplazan.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Action<int>? Wheel { get; set; }

    public DrawnPanel(Action<Graphics, RectangleF, DrawnPanel> paint)
    {
        _paint = paint;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
    }

    /// <summary>Zona que reacciona al clic (y, si se da <paramref name="drag"/>, al arrastre: recibe la X lógica).</summary>
    public void Hit(RectangleF area, Action? click, Action<float>? drag = null) =>
        _hits.Add((area, click, drag is null ? null : p => drag(p.X)));

    /// <summary>Zona arrastrable en las dos direcciones (recibe el punto lógico); <paramref name="end"/> avisa al soltar.</summary>
    public void Hit2D(RectangleF area, Action<PointF> drag, Action? end) => _hits.Add((area, end, drag));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Gfx.HighQuality(g);
        g.ScaleTransform(Gfx.K, Gfx.K);
        _hits.Clear();
        _paint(g, new RectangleF(0, 0, Width / Gfx.K, Height / Gfx.K), this);
    }

    private static PointF Logical(Point p) => new(p.X / Gfx.K, p.Y / Gfx.K);

    private (RectangleF Area, Action? Click, Action<PointF>? Drag)? Find(Point p)
    {
        var lp = new PointF(p.X / Gfx.K, p.Y / Gfx.K);
        for (int i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].Area.Contains(lp)) return _hits[i];
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging is not null) { _dragging(Logical(e.Location)); return; }
        Cursor = Find(e.Location) is not null ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Wheel?.Invoke(e.Delta);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        // Si Windows no tiene activado "desplazar ventanas inactivas al pasar por encima", la rueda va al control con el
        // foco: se lo damos al pasar por encima (en esta ventana no hay nada más que use el teclado).
        if (Wheel is not null && FindForm() is { ContainsFocus: true }) Focus();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (Wheel is not null) Focus();
        if (e.Button != MouseButtons.Left || Find(e.Location) is not { } hit) return;
        if (hit.Drag is not null)
        {
            _dragging = hit.Drag;
            _dragEnd = hit.Click; // en una zona arrastrable, el clic avisa del final del arrastre
            Capture = true;
            hit.Drag(Logical(e.Location));
        }
        else hit.Click?.Invoke();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging is null) return;
        _dragging = null;
        Capture = false;
        var end = _dragEnd;
        _dragEnd = null;
        end?.Invoke();
    }
}
