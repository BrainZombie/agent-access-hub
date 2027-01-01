using StrataPanel;

namespace AIHub
{
    public static class StrataView
    {
        public static Form Create() => new MainForm();

        public static string? CaptureIdle(Form view) => ((MainForm)view).CanUnload ? "" : null;

        public static bool CanClose(Form view, CloseReason reason) =>
            ((MainForm)view).CanCloseInHub(reason);

        public static bool Close(Form view, CloseReason reason) =>
            ((MainForm)view).CloseInHub(reason);
    }
}

namespace StrataPanel
{
    internal sealed partial class MainForm
    {
        private CloseReason? hostCloseReason;
        private bool keepContext;
        internal bool CanUnload => !Visible && !busy && !closing && refresh.Pristine && !keepContext &&
            !chkCompare.Checked && !cbProfile.DroppedDown && log.SelectionLength==0;

        private void OnHubVisibilityChanged(object? sender, EventArgs e)
        {
            if (closing || IsDisposed || Disposing) return;
            pageVisible = Visible;
            if (!Visible)
            {
                timer.Stop();
                return;
            }

            LayoutCards();
            SetControlsEnabled(false);
            timer.Start();
            TriggerRefreshStatus();
        }

        internal bool CanCloseInHub(CloseReason reason)
        {
            if (closing || IsDisposed) return true;
            var args = new FormClosingEventArgs(reason, false);
            CheckHubClosing(args);
            return !args.Cancel;
        }

        internal bool CloseInHub(CloseReason reason)
        {
            if (IsDisposed) return true;
            // WinForms Close() reports UserClosing for an embedded child. Forward
            // the real host reason to the original guard, including OS shutdown.
            hostCloseReason = reason;
            try
            {
                Close();
                return IsDisposed;
            }
            finally
            {
                hostCloseReason = null;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel || closing) return;
            if (!CanCloseInHub(hostCloseReason ?? e.CloseReason))
            {
                e.Cancel = true;
                return;
            }
            StopHubResources();
        }
    }
}
