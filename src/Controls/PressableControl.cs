using System;
using System.Drawing;
using System.Windows.Forms;

namespace AppManager.Controls
{
    /// <summary>自绘按钮和开关共用的按下、取消、键盘激活与焦点反馈。</summary>
    public abstract class PressableControl : Control
    {
        private Keys pressedKey;
        private bool mousePressed;
        protected bool Hovered { get; private set; }
        protected bool Pressed { get { return (mousePressed && Hovered) || pressedKey != Keys.None; } }

        protected PressableControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.UserPaint
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = true;
        }

        protected override void OnClick(EventArgs e)
        {
            MouseEventArgs mouse = e as MouseEventArgs;
            if (!Enabled) return;
            if (mouse != null)
            {
                if (mouse.Button != MouseButtons.Left || !mousePressed) return;
                mousePressed = false;
            }
            OnActivate(e);
        }

        protected virtual void OnActivate(EventArgs e) { base.OnClick(e); }

        protected override void OnMouseEnter(EventArgs e) { Hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Enabled && e.Button == MouseButtons.Left && pressedKey == Keys.None) { mousePressed = true; Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { mousePressed = false; Invalidate(); }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && mousePressed) { mousePressed = false; Invalidate(); }
            base.OnMouseCaptureChanged(e);
        }

        public override bool PreProcessMessage(ref Message msg)
        {
            // 移焦后继承的自动重复不算本控件的一次新按下。
            if (msg.Msg == 0x0100 && (msg.LParam.ToInt64() & 0x40000000L) != 0
                && (msg.WParam == (IntPtr)Keys.Enter || msg.WParam == (IntPtr)Keys.Space)) return true;
            return base.PreProcessMessage(ref msg);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                if (!mousePressed && pressedKey == Keys.None) { pressedKey = e.KeyCode; Invalidate(); }
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Space && e.KeyCode != Keys.Enter) { base.OnKeyUp(e); return; }
            e.Handled = true;
            if (e.KeyCode != pressedKey) return;
            pressedKey = Keys.None;
            Invalidate();
            OnClick(EventArgs.Empty);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e)
        {
            pressedKey = Keys.None;
            mousePressed = false;
            Invalidate();
            base.OnLostFocus(e);
        }
        protected override void OnEnabledChanged(EventArgs e)
        {
            pressedKey = Keys.None;
            Hovered = mousePressed = false;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected void PaintFocusRing(Graphics g, Rectangle bounds, int radius, Color color)
        {
            if (!ShowFocusCues || !Focused || !Enabled) return;
            int inset = DpiHelper.Scale(2, DpiHelper.ForControl(this));
            bounds.Inflate(-inset, -inset);
            using (Pen pen = new Pen(color, Math.Max(1F, inset * 0.75F)))
                Draw.DrawRoundedRect(g, pen, bounds, radius - inset);
        }
    }
}
