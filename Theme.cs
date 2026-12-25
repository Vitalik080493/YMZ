using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StoreShelf {
    enum ButtonIcon { None, Search, Save, Load, Folder, Edit, Delete, Copy, Add, Undo }

    sealed class ActionButton : Button {
        public ButtonIcon Icon { get; set; }
        bool hover,pressed;

        public ActionButton() { DoubleBuffered=true; }
        int IconSize { get { return Math.Max(14,Font.Height); } }
        public override Size GetPreferredSize(Size proposedSize) {
            if(Icon==ButtonIcon.None || String.IsNullOrEmpty(Text))return base.GetPreferredSize(proposedSize);
            var label=TextRenderer.MeasureText(Text,Font,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
            return new Size(label.Width+IconSize+Font.Height/2+Padding.Horizontal+4,
                Math.Max(label.Height,IconSize)+Padding.Vertical+Font.Height/2+4);
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e);hover=true;Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e);hover=false;Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e);pressed=e.Button==MouseButtons.Left;Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e);pressed=false;Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e);pressed=false;Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e);if(e.KeyCode==Keys.Space){pressed=true;Invalidate();} }
        protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e);if(e.KeyCode==Keys.Space){pressed=false;Invalidate();} }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e);pressed=false;Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) {
            if(Width<3 || Height<3)return;
            var g=e.Graphics;
            g.Clear(Parent==null?Theme.Window:Parent.BackColor);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            bool primary=BackColor==Theme.Stock;
            var fill=BackColor;
            if(!Enabled && primary)fill=Color.FromArgb(31,69,67);
            else if(Enabled && pressed)fill=FlatAppearance.MouseDownBackColor;
            else if(Enabled && hover)fill=FlatAppearance.MouseOverBackColor;
            Color ink=Enabled || primary?ForeColor:Theme.Muted;
            Color edge=Enabled?FlatAppearance.BorderColor:primary?Color.FromArgb(72,134,126):Theme.Edge;
            float scale=g.DpiX/96f;
            float arc=Math.Min(8*scale,Math.Min(Width-2,Height-2));
            using(var path=new GraphicsPath()) {
                path.AddArc(0.5f,0.5f,arc,arc,180,90);
                path.AddArc(Width-1-arc,0.5f,arc,arc,270,90);
                path.AddArc(Width-1-arc,Height-1-arc,arc,arc,0,90);
                path.AddArc(0.5f,Height-1-arc,arc,arc,90,90);
                path.CloseFigure();
                using(var brush=new SolidBrush(fill))g.FillPath(brush,path);
                if(FlatAppearance.BorderSize>0)
                    using(var pen=new Pen(edge,Math.Max(1f,scale)))g.DrawPath(pen,path);
            }
            var flags=TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
            int icon=Icon==ButtonIcon.None?0:IconSize;
            int gap=icon>0 && Text.Length>0?Font.Height/2:0;
            int label=Text.Length==0?0:TextRenderer.MeasureText(g,Text,Font,Size.Empty,flags).Width;
            int x=Math.Max(2,(Width-icon-gap-label)/2);
            if(icon>0)DrawIcon(g,ink,x,(Height-icon)/2,icon);
            int start=x+icon+gap;
            if(label>0)TextRenderer.DrawText(g,Text,Font,new Rectangle(start,0,Math.Max(0,Width-start-2),Height),ink,flags|TextFormatFlags.EndEllipsis);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3),ink,fill);
        }
        void DrawIcon(Graphics g,Color color,int x,int y,int size) {
            var state=g.Save();
            g.TranslateTransform(x,y);g.ScaleTransform(size/20f,size/20f);
            using(var p=new Pen(color,1.5f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}) {
                switch(Icon) {
                    case ButtonIcon.Save:
                        g.DrawPolygon(p,new[]{new Point(3,2),new Point(14,2),new Point(17,5),new Point(17,18),new Point(3,18)});
                        g.DrawRectangle(p,6,2,6,5);g.DrawRectangle(p,6,11,8,7);break;
                    case ButtonIcon.Load:
                    case ButtonIcon.Folder:
                        g.DrawPolygon(p,new[]{new Point(2,5),new Point(8,5),new Point(10,7),new Point(18,7),new Point(18,17),new Point(2,17)});
                        if(Icon==ButtonIcon.Load){g.DrawLine(p,10,9,10,14);g.DrawLines(p,new[]{new Point(7,12),new Point(10,15),new Point(13,12)});}break;
                    case ButtonIcon.Delete:
                        g.DrawLine(p,3,5,17,5);g.DrawRectangle(p,7,2,6,3);g.DrawLines(p,new[]{new Point(5,6),new Point(6,18),new Point(14,18),new Point(15,6)});
                        g.DrawLine(p,8,8,8,15);g.DrawLine(p,12,8,12,15);break;
                    case ButtonIcon.Copy:
                        g.DrawRectangle(p,6,3,10,12);g.DrawLines(p,new[]{new Point(4,6),new Point(3,6),new Point(3,18),new Point(12,18)});break;
                    case ButtonIcon.Edit:
                        g.DrawPolygon(p,new[]{new Point(3,17),new Point(4,12),new Point(14,2),new Point(18,6),new Point(8,16)});
                        g.DrawLine(p,12,4,16,8);break;
                    case ButtonIcon.Search:g.DrawEllipse(p,2,2,11,11);g.DrawLine(p,12,12,18,18);break;
                    case ButtonIcon.Add:g.DrawLine(p,3,10,17,10);g.DrawLine(p,10,3,10,17);break;
                    case ButtonIcon.Undo:
                        g.DrawLines(p,new[]{new Point(7,3),new Point(3,7),new Point(7,11)});
                        g.DrawLine(p,3,7,11,7);g.DrawArc(p,6,7,11,10,270,180);g.DrawLine(p,11,17,7,17);break;
                }
            }
            g.Restore(state);
        }
    }

    sealed class ZoomBox : ComboBox {
        readonly Panel arrow=new Panel { BackColor=Theme.Panel,TabStop=false };
        public ZoomBox() {
            arrow.Paint+=(s,e)=> {
                float x=arrow.Width/2f,y=arrow.Height/2f,r=Font.Height*.22f;
                e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                using(var p=new Pen(Theme.Text,1.5f))e.Graphics.DrawLines(p,new[]{new PointF(x-r,y-r/2),new PointF(x,y+r/2),new PointF(x+r,y-r/2)});
            };
            arrow.MouseDown+=(s,e)=> { if(e.Button==MouseButtons.Left){Focus();DroppedDown=!DroppedDown;} };
            Controls.Add(arrow);
        }
        protected override void OnLayout(LayoutEventArgs e) {
            base.OnLayout(e);
            if(arrow!=null)arrow.Bounds=new Rectangle(Width-SystemInformation.VerticalScrollBarWidth-2,1,SystemInformation.VerticalScrollBarWidth+1,Math.Max(1,Height-2));
        }
    }

    static class Theme {
        public static readonly Color Window=Color.FromArgb(26,30,32), Panel=Color.FromArgb(34,40,43),
            Canvas=Color.FromArgb(25,31,34), Field=Color.FromArgb(29,35,38),
            Tile=Color.FromArgb(55,63,67), Edge=Color.FromArgb(97,112,118),
            Line=Color.FromArgb(64,76,80), Text=Color.FromArgb(243,242,235), Muted=Color.FromArgb(181,195,197),
            Teal=Color.FromArgb(92,214,199), Stock=Color.FromArgb(28,92,86),
            Amber=Color.FromArgb(255,195,84), Selection=Color.FromArgb(111,77,26),
            Match=Color.FromArgb(56,83,115), MatchEdge=Color.FromArgb(151,198,251), Danger=Color.FromArgb(255,153,146);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
        [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr window,string app,string classes);
        public static void NativeFrame(Control control) {
            control.HandleCreated+=(s,e)=>SetWindowTheme(control.Handle,"DarkMode_Explorer",null);
        }
        public static void FormColors(Form form) {
            form.BackColor=Window;
            form.ForeColor=Text;
            form.HandleCreated+=(s,e)=> {
                int enabled=1;
                if(DwmSetWindowAttribute(form.Handle,20,ref enabled,4)!=0)
                    DwmSetWindowAttribute(form.Handle,19,ref enabled,4);
            };
        }
        public static void ButtonColors(Button button,bool primary) {
            button.FlatStyle=FlatStyle.Flat;
            button.UseVisualStyleBackColor=false;
            button.BackColor=primary?Stock:Panel;
            button.ForeColor=primary?Color.White:Text;
            button.FlatAppearance.BorderColor=primary?Teal:Edge;
            button.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(35,108,101):Tile;
            button.FlatAppearance.MouseDownBackColor=Field;
        }
        public static void Input(Control control) {
            NativeFrame(control);
            control.BackColor=Field;
            control.ForeColor=Text;
            var box=control as TextBoxBase;
            if(box!=null)box.BorderStyle=BorderStyle.FixedSingle;
            var list=control as ListBox;
            if(list!=null)list.BorderStyle=BorderStyle.FixedSingle;
        }
        public static void DrawRow(object sender,DrawItemEventArgs e) {
            var control=(Control)sender;
            bool selected=(e.State & DrawItemState.Selected)!=0;
            using(var fill=new SolidBrush(selected?Stock:Field))e.Graphics.FillRectangle(fill,e.Bounds);
            if(e.Index<0)return;
            var list=control as ListBox;
            string value=list!=null?list.GetItemText(list.Items[e.Index]):((ComboBox)control).GetItemText(((ComboBox)control).Items[e.Index]);
            var bounds=Rectangle.Inflate(e.Bounds,-4,0);
            TextRenderer.DrawText(e.Graphics,value,e.Font,bounds,Text,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        }
        public static void NameDialog(Form form,TextBox input,Button accept,Button cancel) {
            FormColors(form);
            Input(input);
            ButtonColors(accept,true);
            ButtonColors(cancel,false);
        }
        public static TextureBrush DotGrid() {
            using(var tile=new Bitmap(16,16)) {
                using(var g=Graphics.FromImage(tile))g.Clear(Canvas);
                tile.SetPixel(8,8,Line);
                return new TextureBrush(tile,WrapMode.Tile);
            }
        }
    }
}
