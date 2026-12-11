using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace TaskDeck;

// 盖在挂孔上的小窗口（分层窗口，按像素透明）。挂孔在主窗口上是真的镂空，这个小窗口负责：
// 孔里垫一层很淡的底色（完全透明的地方点击会穿到桌面），鼠标移上来显示橙边和提示条，点一下钉住或取下，钉住时画一颗六角螺栓。
// 提示条透明的部分点击会穿下去，落回主窗口。
sealed class PinOverlay : Form
{
    public Action? OnToggle;
    public bool Pinned;
    bool hovering;
    GraphicsPath? slot;          // 孔的形状，用这个小窗口自己的像素坐标
    Rectangle slotRect;          // 孔所在的区域（小窗口内部坐标），只有这里响应点击
    float pxPerPoint = 1;

    public PinOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Cursor = Cursors.Hand;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void Dispose(bool disposing)
    {
        if (disposing) { slot?.Dispose(); slot = null; }
        base.Dispose(disposing);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)Native.MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    // 主窗口挪动、缩放或换了 DPI 后调用：screenSlot 是孔在屏幕上的像素位置，slotPath 是孔的形状（以孔的左上角为原点）。
    public void Place(Rectangle screenSlot, GraphicsPath slotPath, float pixelsPerPoint)
    {
        pxPerPoint = pixelsPerPoint;
        int pad = (int)Math.Ceiling((Round ? 8 : 4) * pixelsPerPoint);
        int hintW = (int)(150 * pixelsPerPoint), hintH = (int)(26 * pixelsPerPoint);
        int width = Math.Max(screenSlot.Width + pad * 2, hintW);
        int height = screenSlot.Height + pad * 2 + hintH;
        int left = screenSlot.X + screenSlot.Width / 2 - width / 2;
        Bounds = new Rectangle(left, screenSlot.Y - pad, width, height);
        offset = new Point(left - screenSlot.X, -pad);
        slotRect = new Rectangle(screenSlot.X - left - pad, 0, screenSlot.Width + pad * 2, screenSlot.Height + pad * 2);
        slot?.Dispose();
        slot = (GraphicsPath)slotPath.Clone();
        using (var shift = new Matrix()) { shift.Translate(screenSlot.X - left, pad); slot.Transform(shift); }
        Redraw();
    }

    Point offset;   // 小窗口左上角相对孔左上角的位置

    // 工卡挪动时调用：大小和画面都不变，只挪位置。
    public void MoveTo(Point screenSlotTopLeft) => Location = new Point(screenSlotTopLeft.X + offset.X, screenSlotTopLeft.Y + offset.Y);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool inside = slotRect.Contains(e.Location);
        if (inside != hovering) { hovering = inside; Redraw(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { if (hovering) { hovering = false; Redraw(); } base.OnMouseLeave(e); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && slotRect.Contains(e.Location)) OnToggle?.Invoke();
        base.OnMouseUp(e);
    }

    public void Redraw()
    {
        if (!IsHandleCreated || slot == null || Width <= 0 || Height <= 0) return;
        using var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PaintSlot(g, slot, Pinned, hovering, pxPerPoint);
            if (hovering) PaintHint(g);
        }
        Push(bitmap);
    }

    void PaintHint(Graphics g)
    {
        string text = Pinned ? "已钉在最上层 · 点一下取下" : "点一下：钉在最上层";
        float s = pxPerPoint;
        var box = new RectangleF((Width - 150 * s) / 2, slotRect.Bottom + 2 * s, 150 * s, 20 * s);
        using (var round = Rounded(box, 4 * s))
        using (var fill = new SolidBrush(Round ? Color.FromArgb(245, Tint) : Color.FromArgb(245, 242, 107, 13)))
            g.FillPath(fill, round);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Microsoft YaHei UI", 8.5f * s, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, Brushes.White, box, format);
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // 孔上面画的东西。真工卡和离屏出图都用这一个函数（和苹果版 PinView.paint 一样的画法）。
    // 钉子的颜色和样子跟着皮肤走（启动时从设计文件读进来）。
    public static Color Tint = Color.FromArgb(255, 255, 122, 26);
    public static bool Round;

    public static void PaintSlot(Graphics g, GraphicsPath slot, bool pinned, bool hovering, float s)
    {
        var orange = Tint;
        using (var bg = new SolidBrush(Color.FromArgb(hovering ? 56 : 31, 0, 0, 0))) g.FillPath(bg, slot);
        if (hovering || pinned)
            using (var pen = new Pen(orange, (hovering ? 2f : 1.2f) * s)) g.DrawPath(pen, slot);
        if (!pinned) return;
        var box = slot.GetBounds();
        var c = new PointF(box.X + box.Width / 2, box.Y + box.Height / 2);
        float r = Math.Min(box.Width, box.Height) / 2 - 0.5f * s;
        if (Round)
        {
            // 圆图钉：一颗带高光的彩色圆头，比孔大一圈。
            float big = r + 2.5f * s;
            using (var shadow = new SolidBrush(Color.FromArgb(56, 0, 0, 0))) g.FillEllipse(shadow, c.X - big, c.Y - big + 0.8f * s, big * 2, big * 2);
            using (var cap = new SolidBrush(orange)) g.FillEllipse(cap, c.X - big, c.Y - big, big * 2, big * 2);
            using (var shine = new SolidBrush(Color.FromArgb(153, 255, 255, 255))) g.FillEllipse(shine, c.X - big * 0.5f, c.Y - big * 0.55f, big * 0.6f, big * 0.5f);
            return;
        }
        PointF[] Hex(float rad) => Enumerable.Range(0, 6).Select(i => new PointF(c.X + (float)Math.Cos(i * Math.PI / 3) * rad, c.Y + (float)Math.Sin(i * Math.PI / 3) * rad)).ToArray();
        float ring = r + 1.5f * s;
        using (var washer = new SolidBrush(Color.FromArgb(242, 20, 20, 20))) g.FillEllipse(washer, c.X - ring, c.Y - ring, ring * 2, ring * 2);
        using (var head = new SolidBrush(orange)) g.FillPolygon(head, Hex(r));
        using (var rim = new Pen(Color.FromArgb(140, 255, 255, 255), Math.Max(0.8f * s, r * 0.12f))) g.DrawPolygon(rim, Hex(r));
        // 屏幕坐标 y 向下，苹果版 y 向上，所以一字槽的斜向在这里翻过来，看起来才一样。
        using var groove = new Pen(Color.FromArgb(230, 13, 13, 13), Math.Max(1.6f * s, r * 0.24f));
        g.DrawLine(groove, c.X - r * 0.55f, c.Y + r * 0.3f, c.X + r * 0.55f, c.Y - r * 0.3f);
    }

    void Push(Bitmap bitmap)
    {
        IntPtr screen = Native.GetDC(IntPtr.Zero), memory = Native.CreateCompatibleDC(screen);
        IntPtr hbitmap = bitmap.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(memory, hbitmap);
        try
        {
            var size = new Native.SIZE { CX = bitmap.Width, CY = bitmap.Height };
            var source = new Native.POINT();
            var top = new Native.POINT { X = Left, Y = Top };
            var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            Native.UpdateLayeredWindow(Handle, screen, ref top, ref size, memory, ref source, 0, ref blend, 2);
        }
        finally
        {
            Native.SelectObject(memory, old); Native.DeleteObject(hbitmap);
            Native.DeleteDC(memory); Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
