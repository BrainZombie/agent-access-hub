using System.Drawing.Drawing2D;
using System.Reflection;

namespace AIHub;

internal sealed partial class ChatGPTPanel
{
    static GraphicsPath Rounded(RectangleF box, float radius)
    {
        var p=new GraphicsPath();
        float d=radius*2;
        p.AddArc(box.X,box.Y,d,d,180,90);
        p.AddArc(box.Right-d,box.Y,d,d,270,90);
        p.AddArc(box.Right-d,box.Bottom-d,d,d,0,90);
        p.AddArc(box.X,box.Bottom-d,d,d,90,90);
        p.CloseFigure();
        return p;
    }

    sealed class CommandButton : Button
    {
        readonly bool primary,hero;
        readonly string icon;
        bool hot;
        internal CommandButton(string title,bool filled,string glyph)
        {
            Text=title;
            AccessibleName=title;
            primary=filled;
            icon=glyph;
            hero=glyph!=null;
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false;
            BackColor=Color.White;
            Cursor=Cursors.Hand;
            DoubleBuffered=true;
            Font=new Font("Microsoft YaHei UI",hero?10f:9.3f,primary||hero?FontStyle.Bold:FontStyle.Regular);
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.Clear(hero ? Color.FromArgb(232,232,255) : Color.White);
            if(hero && Parent is ChatGPTPanel pane && pane.artwork!=null){
                var save=g.Save();
                g.TranslateTransform(-Left,-Top);
                pane.PaintHero(g);
                g.Restore(save);
            }
            float z=DeviceDpi/96f;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var r=new RectangleF(z,z,Width-2*z,Height-2*z);
            using var path=Rounded(r,Math.Min(11*z,r.Height/2));
            var light=hot?Color.FromArgb(226,225,255):hero?Color.White:Color.FromArgb(241,242,255);
            var fill=primary ? (hot?Color.FromArgb(73,66,185):Accent) : light;
            var ink=!Enabled?Color.FromArgb(135,137,163):primary?Color.White:Accent;
            using var brush=new SolidBrush(Enabled?fill:Color.FromArgb(236,237,246));
            g.FillPath(brush,path);
            if(Focused || hero && !primary){
                using var pen=new Pen(Focused?Color.FromArgb(227,112,161):Color.FromArgb(194,195,241),Focused?2*z:z);
                g.DrawPath(pen,path);
            }
            var bounds=ClientRectangle;
            if(hero){
                int pad=(int)(23*z);
                using var glyph=new Font("Segoe MDL2 Assets",12f);
                TextRenderer.DrawText(g,icon,glyph,new Rectangle((int)(12*z),0,pad,Height),ink,
                    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
                bounds.X+=pad;bounds.Width-=pad;
            }
            TextRenderer.DrawText(g,Text,Font,bounds,ink,TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        }
    }

    Rectangle heroBox,processBox,systemBox,reviewBox,toolsBox;
    Bitmap artwork;
    readonly System.Windows.Forms.Timer settle=new(){Interval=110};
    bool layoutReady;
    int D(int n)=>(int)Math.Round(n*DeviceDpi/96.0);
    Rectangle Rect(int x,int y,int w,int h)=>new(D(x),D(y),D(w),D(h));
    void FitPage()
    {
        if(!layoutReady || IsDisposed || Disposing)return;
        SuspendLayout();
        int width=ClientSize.Width*96/DeviceDpi, height=ClientSize.Height*96/DeviceDpi;
        int w=width-28,x=14;
        bool small=width<820;
        void At(Control c,int left,int top,int wide,int tall)=>c.Bounds=Rect(left,top,wide,tall);
        int hero=height>=690?181:164;
        int toolsH=small?148:108;
        int tableY=hero+56, reviewY=height-toolsH-102, tableH=reviewY-tableY-12;
        int side=small?w:Math.Clamp(w/3,276,385);
        int main=small?w:w-side-13;
        int sysY=small?reviewY-209:tableY;
        int sysH=small?197:tableH;
        int sysX=small?x:x+main+13;
        if(small)tableH=sysY-tableY-12;
        var next=Rect(x,4,w,hero);
        if(artwork!=null && next.Size!=heroBox.Size){settle.Stop();settle.Start();}
        heroBox=next;
        processBox=Rect(x,tableY,main,tableH);
        systemBox=Rect(sysX,sysY,side,sysH);
        reviewBox=Rect(x,reviewY,w,78);
        toolsBox=Rect(x,reviewY+90,w,toolsH);
        int textW=Math.Min(w-52,Math.Max(420,w*54/100));
        At(observer,x+30,19,textW,22);
        At(summary,x+26,43,textW,40);
        At(note,x+29,82,textW,23);
        At(admin,x+26,hero-55,152,43);
        At(standard,x+188,hero-55,157,43);
        At(lastAction,x+23,hero+10,w-28,36);
        At(processLabel,x+20,tableY+11,124,31);
        At(refresh,x+main-208,tableY+11,87,32);
        At(instances,x+main-115,tableY+11,98,32);
        At(count,x+20,tableY+45,main-36,22);
        At(chain,x+16,tableY+75,main-32,tableH-88);
        int cols=Math.Max(D(410),chain.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-D(3));
        int remaining=cols;
        int[] portions=[28,13,15,19];
        for(int i=0;i<portions.Length;i++){chain.Columns[i].Width=cols*portions[i]/100;remaining-=chain.Columns[i].Width;}
        chain.Columns[4].Width=remaining;
        At(systemLabel,sysX+20,sysY+11,side-38,31);
        int stride=(sysH-54)/4;
        for(int i=0;i<4;i++){
            int top=sysY+44+i*stride;
            if(stride>=43){
                At(keys[i],sysX+20,top,side-40,19);
                At(values[i],sysX+20,top+18,side-40,23);
            }else{
                At(keys[i],sysX+18,top,84,stride);
                At(values[i],sysX+103,top,side-116,stride);
            }
        }
        At(reviewTitle,x+22,reviewY+10,w-262,27);
        At(reviewText,x+22,reviewY+38,w-262,25);
        At(details,x+w-231,reviewY+20,87,37);
        At(recheck,x+w-138,reviewY+20,121,37);
        int ty=reviewY+90;
        At(toolsLabel,x+20,ty+8,122,31);
        At(healthNote,x+143,ty+10,w-165,28);
        int number=small?3:5;
        int step=(w-28)/number;
        for(int i=0;i<tools.Length;i++)
            At(tools[i],x+17+i%number*step,ty+49+i/number*42,step-7,36);
        ResumeLayout(false);
        Invalidate();
    }

    void PaintHero(Graphics g)
    {
        if(artwork==null || artwork.Size!=heroBox.Size && !settle.Enabled){
            artwork?.Dispose();
            artwork=new Bitmap(heroBox.Width,heroBox.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var canvas=Graphics.FromImage(artwork);
            int w=artwork.Width,h=artwork.Height;
            var pale=Color.FromArgb(232,232,255);
            canvas.Clear(pale);
            using var stream=Assembly.GetEntryAssembly()?.GetManifestResourceStream("sky.png");
            if(stream!=null){
                using var image=Image.FromStream(stream);
                float width=Math.Max(h*3.6f,Math.Min(h*4.5f,w*.85f));
                float height=width*image.Height/image.Width;
                canvas.InterpolationMode=InterpolationMode.HighQualityBicubic;
                canvas.DrawImage(image,w-width,(h-height)*.41f,width,height);
                using var shade=new LinearGradientBrush(new Point(0,0),new Point(w,0),pale,Color.Transparent);
                shade.InterpolationColors=new ColorBlend{
                    Positions=[0f,.39f,.61f,.82f,1f],
                    Colors=[pale,pale,Color.FromArgb(195,pale),Color.FromArgb(0,pale),Color.FromArgb(0,pale)]};
                if(w<D(740)){
                    using var fog=new SolidBrush(Color.FromArgb(160,pale));canvas.FillRectangle(fog,0,0,w,h);
                }
                canvas.FillRectangle(shade,0,0,w,h);
            }
        }
        using var mask=Rounded(heroBox,D(21));
        var save=g.Save();g.SetClip(mask,CombineMode.Intersect);
        if(artwork.Size==heroBox.Size)g.DrawImageUnscaled(artwork,heroBox.Location);
        else g.DrawImage(artwork,heroBox);
        g.Restore(save);
    }

    void StyleChain()
    {
        if(SystemInformation.HighContrast)return;
        chain.OwnerDraw=true;
        const TextFormatFlags flags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|
            TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
        chain.DrawColumnHeader+=(_,e)=>{
            using var brush=new SolidBrush(Sky);
            e.Graphics.FillRectangle(brush,e.Bounds);
            TextRenderer.DrawText(e.Graphics,e.Header.Text,chain.Font,Rectangle.Inflate(e.Bounds,-D(6),0),Muted,flags);
        };
        chain.DrawItem+=(_,e)=>{if(chain.View!=View.Details)e.DrawDefault=true;};
        chain.DrawSubItem+=(_,e)=>{
            var g=e.Graphics;
            var box=e.Bounds;
            using var bg=new SolidBrush(e.Item.Selected?Color.FromArgb(229,230,255):
                e.ItemIndex%2==0?Color.White:Color.FromArgb(249,250,255));
            g.FillRectangle(bg,box);
            var text=e.SubItem.Text;
            Color ink=e.Item.ForeColor;
            var content=Rectangle.Inflate(box,-D(6),0);
            if(e.ColumnIndex==3 && text!="—"){
                bool admin=text=="管理员", normal=text=="普通权限";
                ink=admin?Color.FromArgb(15,105,93):normal?Accent:Warning;
                var tag=Rectangle.Inflate(box,-D(3),-D(3));
                tag.Width=Math.Min(tag.Width,D(72));
                if(tag.Width>D(16) && tag.Height>D(12)){
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    using var path=Rounded(tag,D(6));
                    using var fill=new SolidBrush(admin?Color.FromArgb(221,247,238):normal?
                        Color.FromArgb(233,232,255):Color.FromArgb(255,237,221));
                    g.FillPath(fill,path);
                    content=tag;
                }
            }
            TextRenderer.DrawText(g,text,chain.Font,content,ink,e.ColumnIndex==3 && text!="—"?
                flags|TextFormatFlags.HorizontalCenter:flags);
        };
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if(!layoutReady || heroBox.IsEmpty)return;
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(e.ClipRectangle.IntersectsWith(heroBox))PaintHero(g);
        using var border=new Pen(Rule);
        foreach(var box in new[]{processBox,systemBox,reviewBox,toolsBox}){
            if(!e.ClipRectangle.IntersectsWith(box))continue;
            using var path=Rounded(box,D(17));
            g.FillPath(Brushes.White,path);g.DrawPath(border,path);
        }
        using var dot=new SolidBrush(lastAction.ForeColor);
        g.FillEllipse(dot,D(20),lastAction.Top+D(15),D(7),D(7));
        using var mark=new SolidBrush(Accent);
        g.FillRectangle(mark,reviewBox.Left+D(10),reviewBox.Top+D(21),D(3),D(36));
    }
}
