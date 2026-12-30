using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using AetherSave.Core;

namespace AetherSave.Engines
{
    /// <summary>
    /// Zero-bloat, non-activating Always-On-Top In-Game Mini HUD Overlay (Toggled anytime via [F10] or UI).
    /// Uses WS_EX_NOACTIVATE + TopMost so viewing or dragging the HUD never steals focus or minimizes the game!
    /// </summary>
    public class InGameOverlayForm : Form
    {
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WM_NCHITTEST = 0x0084;
        private const int HTCAPTION = 0x0002;

        private readonly MemoryTrainerEngine _trainer;
        private readonly TimeMachineEngine _timeMachine;
        private readonly System.Windows.Forms.Timer _refreshTimer;

        public InGameOverlayForm(MemoryTrainerEngine trainer, TimeMachineEngine timeMachine)
        {
            _trainer = trainer;
            _timeMachine = timeMachine;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(14, 19, 28);
            Opacity = 0.90;
            Width = 296;
            Height = 190;

            Rectangle screen = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(Math.Max(20, screen.Right - Width - 22), 24);

            _refreshTimer = new System.Windows.Forms.Timer();
            _refreshTimer.Interval = 250;
            _refreshTimer.Tick += delegate
            {
                if (Visible)
                {
                    AdjustDynamicHeight();
                    Invalidate();
                }
            };
            _refreshTimer.Start();
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                // Allow dragging the overlay anywhere on screen without stealing keyboard focus
                m.Result = new IntPtr(HTCAPTION);
                return;
            }
            base.WndProc(ref m);
        }

        public bool ToggleOverlay()
        {
            if (Visible)
            {
                Hide();
                return false;
            }
            AdjustDynamicHeight();
            Show();
            return true;
        }

        private void AdjustDynamicHeight()
        {
            List<ActiveCheatEntry> cheats = _trainer.GetActiveCheats();
            int rows = Math.Max(1, Math.Min(cheats.Count, 8));
            int targetH = 118 + (rows * 24);
            if (Height != targetH) Height = targetH;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(14, 19, 28)))
            using (Pen border = new Pen(Color.FromArgb(59, 130, 246), 1.5f))
            {
                g.FillRectangle(bg, rect);
                g.DrawRectangle(border, rect);
            }

            using (Font titleFont = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            using (Font subFont = new Font("Segoe UI", 8.0f, FontStyle.Regular))
            using (Font monoFont = new Font("Consolas", 8.5f, FontStyle.Bold))
            using (SolidBrush whiteBrush = new SolidBrush(Color.FromArgb(241, 245, 249)))
            using (SolidBrush mutedBrush = new SolidBrush(Color.FromArgb(148, 163, 184)))
            using (SolidBrush cyanBrush = new SolidBrush(Color.FromArgb(96, 165, 250)))
            using (SolidBrush greenBrush = new SolidBrush(Color.FromArgb(52, 211, 153)))
            using (SolidBrush amberBrush = new SolidBrush(Color.FromArgb(251, 191, 36)))
            {
                // Header
                g.DrawString("AETHERSAVE HUD", titleFont, cyanBrush, 12, 10);
                double spd = _trainer.GetCurrentTacticalSpeed();
                string spdText = spd == 0.0 ? "[F11] PAUSED" : (spd < 0.99 ? ("[F11] " + spd.ToString("0.##") + "x SLOW") : "[F11] 1.0x");
                SizeF spdSz = g.MeasureString(spdText, monoFont);
                g.DrawString(spdText, monoFont, spd < 0.99 ? amberBrush : mutedBrush, Width - spdSz.Width - 10, 11);

                using (Pen sep = new Pen(Color.FromArgb(38, 50, 68), 1f))
                {
                    g.DrawLine(sep, 10, 32, Width - 10, 32);
                }

                // Active Cheats List
                List<ActiveCheatEntry> cheats = _trainer.GetActiveCheats();
                int y = 40;
                if (cheats.Count == 0)
                {
                    g.DrawString("Belum ada cheat aktif (F1-F8)", subFont, mutedBrush, 12, y + 2);
                    y += 24;
                }
                else
                {
                    int limit = Math.Min(cheats.Count, 8);
                    for (int i = 0; i < limit; i++)
                    {
                        ActiveCheatEntry c = cheats[i];
                        string hk = string.IsNullOrEmpty(c.Hotkey) ? "--" : c.Hotkey;
                        string lbl = c.Label ?? "Cheat";
                        if (lbl.Length > 21) lbl = lbl.Substring(0, 20) + "…";

                        g.DrawString("[" + hk + "]", monoFont, cyanBrush, 12, y);
                        g.DrawString(lbl, subFont, whiteBrush, 46, y);

                        string st = c.IsFrozen ? "ON" : "OFF";
                        SizeF stSz = g.MeasureString(st, monoFont);
                        g.DrawString(st, monoFont, c.IsFrozen ? greenBrush : mutedBrush, Width - stSz.Width - 12, y);
                        y += 24;
                    }
                }

                // Footer Bar
                int footerY = Height - 48;
                using (Pen sep = new Pen(Color.FromArgb(38, 50, 68), 1f))
                {
                    g.DrawLine(sep, 10, footerY, Width - 10, footerY);
                }

                string watched = _timeMachine.GetWatchedTarget();
                string tmStatus = string.IsNullOrEmpty(watched)
                    ? "F5 Save / F9 Rewind: Belum diset"
                    : "F5 Quick Save  •  F9 Rewind Aktif";
                g.DrawString(tmStatus, subFont, string.IsNullOrEmpty(watched) ? mutedBrush : greenBrush, 12, footerY + 7);
                g.DrawString("Tekan [F10] sembunyikan HUD  •  Geser dgn mouse", subFont, mutedBrush, 12, footerY + 24);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _refreshTimer != null)
            {
                _refreshTimer.Stop();
                _refreshTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
