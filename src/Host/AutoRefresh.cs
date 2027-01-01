using System.Drawing.Drawing2D;

// Retain CheckBox keyboard and accessibility behavior under the custom appearance.
internal sealed class AutoRefresh:CheckBox
{
    public AutoRefresh(){
        Text=AccessibleName="自动刷新";
        Checked=true;AutoSize=false;DoubleBuffered=true;Cursor=Cursors.Hand;
        SetStyle(ControlStyles.UserPaint|ControlStyles.ResizeRedraw,true);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;float z=DeviceDpi/96f,h=Height/z;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(z,z);
        Style.Box(g,Checked?Style.Accent:Style.C("8791AB"),new(2,h/2-9,32,18),9);
        g.FillEllipse(Brushes.White,Checked?18:5,h/2-6.5f,13,13);
        Style.Text(g,Text,Style.Ink,new(40,0,64,h),13,true);
        if(Focused&&ShowFocusCues)Style.Box(g,Color.Transparent,new(0,1,Width/z-1,h-2),6,Style.Accent);
    }
}
