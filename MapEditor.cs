using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace StoreShelf {
    sealed class MapEditor : Form {
        readonly Store store;
        readonly MapGrid grid;
        readonly Label status=new Label { Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true };
        readonly Button remove=new ActionButton { Icon=ButtonIcon.Delete, Text="Удалить витрину", AutoSize=true, Enabled=false };
        readonly Button save=new ActionButton { Icon=ButtonIcon.Save,Text="Сохранить карту", AutoSize=true, Enabled=false };

        public MapEditor(Store store) {
            this.store=store;
            Theme.FormColors(this);
            Text="Редактирование витрин";
            Font=new Font("Segoe UI",10);
            StartPosition=FormStartPosition.CenterParent;
            MinimumSize=new Size(650,420);
            Size=new Size(1120,760);
            MinimizeBox=false;

            var root=new TableLayoutPanel { Dock=DockStyle.Fill, RowCount=3, ColumnCount=1, Padding=new Padding(10) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(new Label { Text="Выделите свободные клетки для новой витрины. Чтобы переместить витрину, перетащите её. Для удаления выберите её щелчком.", Dock=DockStyle.Fill, AutoSize=true, Padding=new Padding(0,0,0,8) },0,0);
            var scroll=new Panel { Dock=DockStyle.Fill, AutoScroll=true, BorderStyle=BorderStyle.FixedSingle, BackColor=Theme.Canvas };
            Theme.NativeFrame(scroll);
            grid=new MapGrid(store.Blocks);
            grid.CreateRequested+=CreateShelf;
            grid.SelectionChanged+=()=>remove.Enabled=grid.Selected!=null;
            grid.Edited+=()=> { save.Enabled=true; status.Text="Есть несохранённые изменения"; };
            grid.Hint+=s=>status.Text=s;
            scroll.Controls.Add(grid);
            root.Controls.Add(scroll,0,1);

            var footer=new TableLayoutPanel { Dock=DockStyle.Fill, AutoSize=true, ColumnCount=4, Padding=new Padding(0,6,0,0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var cancel=new ActionButton { Text="Отмена", AutoSize=true, DialogResult=DialogResult.Cancel };
            Theme.ButtonColors(save,true);
            Theme.ButtonColors(remove,false);
            remove.ForeColor=Theme.Danger;
            remove.Click+=(s,e)=>RemoveShelf();
            Theme.ButtonColors(cancel,false);
            save.Click+=(s,e)=>Save();
            CancelButton=cancel;
            footer.Controls.Add(status,0,0);
            footer.Controls.Add(remove,1,0);
            footer.Controls.Add(save,2,0);
            footer.Controls.Add(cancel,3,0);
            root.Controls.Add(footer,0,2);
            Controls.Add(root);
        }

        void RemoveShelf() {
            var selected=grid.Selected;
            if(selected==null)return;
            if(MessageBox.Show(this,store.RemovalPrompt(selected,grid.Blocks),"Удалить витрину",
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                grid.RemoveSelected();
        }

        void CreateShelf(Rectangle cells) {
            using(var dialog=new Form { Text="Новая витрина", Font=Font, ClientSize=new Size(390,145),
                FormBorderStyle=FormBorderStyle.FixedDialog, StartPosition=FormStartPosition.CenterParent,
                MaximizeBox=false, MinimizeBox=false, ShowInTaskbar=false }) {
                var name=new TextBox { Left=12, Top=37, Width=366 };
                var error=new Label { Left=12, Top=68, Width=366, ForeColor=Theme.Danger };
                var create=new ActionButton { Text="Добавить", AutoSize=true, Left=174, Top=103 };
                var cancel=new ActionButton { Text="Отмена", AutoSize=true, Left=280, Top=103, DialogResult=DialogResult.Cancel };
                string id=null;
                create.Click+=(s,e)=> {
                    id=Store.Normalize(name.Text);
                    if(id.Length==0) error.Text="Введите имя витрины.";
                    else if(grid.Blocks.Any(b=>String.Equals(b.Id,id,StringComparison.OrdinalIgnoreCase)))
                        error.Text="На карте уже есть витрина с таким именем.";
                    else {
                        // A legacy import may have a shelf card without a map position.
                        Shelf existing;
                        if(store.Shelves.TryGetValue(id,out existing)) id=existing.Id;
                        dialog.DialogResult=DialogResult.OK;
                        return;
                    }
                    name.Focus();
                    name.SelectAll();
                };
                dialog.Controls.AddRange(new Control[]{ new Label { Text="Имя витрины", Left=12, Top=12, AutoSize=true },name,error,create,cancel });
                dialog.AcceptButton=create;
                Theme.NameDialog(dialog,name,create,cancel);
                dialog.CancelButton=cancel;
                dialog.ActiveControl=name;
                if(dialog.ShowDialog(this)==DialogResult.OK) grid.AddShelf(id,cells);
            }
        }

        void Save() {
            try { store.SaveLayout(grid.Blocks); DialogResult=DialogResult.OK; }
            catch(Exception ex) { MessageBox.Show(this,ex.Message,"Не удалось сохранить карту",MessageBoxButtons.OK,MessageBoxIcon.Error); }
        }
    }

    sealed class MapGrid : Control {
        public const int Limit=256;
        const int Pitch=40;
        public readonly List<Block> Blocks;
        public event Action<Rectangle> CreateRequested;
        public event Action Edited;
        public event Action SelectionChanged;
        public Block Selected { get; private set; }
        public event Action<string> Hint;
        Rectangle gridBounds;
        Block moving;
        Point anchor;
        Rectangle preview;
        bool dragging,valid;

        public MapGrid(IEnumerable<Block> blocks) {
            Blocks=blocks.Select(b=>b.Copy()).ToList();
            DoubleBuffered=true;
            BackColor=Theme.Canvas;
            Cursor=Cursors.Cross;
            Expand();
        }

        void Expand() {
            var oldOrigin=gridBounds.Location;
            var scroll=Parent as ScrollableControl;
            var position=scroll==null?Point.Empty:scroll.AutoScrollPosition;
            var bounds=Block.PlanBounds(Blocks,21,14);
            gridBounds=Rectangle.FromLTRB(
                Math.Max(-Limit,bounds.Left-4), Math.Max(-Limit,bounds.Top-3),
                Math.Min(Limit,bounds.Right+8), Math.Min(Limit,bounds.Bottom+6));
            Size=new Size(gridBounds.Width*Pitch+1,gridBounds.Height*Pitch+1);
            if(scroll!=null && oldOrigin!=gridBounds.Location)
                scroll.AutoScrollPosition=new Point(Math.Max(0,-position.X+(oldOrigin.X-gridBounds.X)*Pitch),
                    Math.Max(0,-position.Y+(oldOrigin.Y-gridBounds.Y)*Pitch));
        }
        public void AddShelf(string id,Rectangle cells) {
            var block=new Block { Id=id, Cells=cells };
            Blocks.Add(block);
            SelectBlock(block);
            FinishEdit();
        }
        void SelectBlock(Block block) {
            Selected=block;
            if(SelectionChanged!=null)SelectionChanged();
            Invalidate();
        }
        public void RemoveSelected() {
            if(Selected==null || !Blocks.Remove(Selected))return;
            SelectBlock(null);
            FinishEdit();
        }
        void FinishEdit() {
            Expand();
            Invalidate();
            if(Edited!=null)Edited();
        }
        Point CellAt(Point p) {
            return new Point(gridBounds.X+(int)Math.Floor(p.X/(double)Pitch),gridBounds.Y+(int)Math.Floor(p.Y/(double)Pitch));
        }
        Block At(Point cell) { return Blocks.FirstOrDefault(b=>b.Cells.Contains(cell)); }

        void UpdatePreview(Point cell) {
            if(moving==null)
                preview=Rectangle.FromLTRB(Math.Min(anchor.X,cell.X),Math.Min(anchor.Y,cell.Y),
                    Math.Max(anchor.X,cell.X)+1,Math.Max(anchor.Y,cell.Y)+1);
            else {
                preview=moving.Cells;
                preview.Offset(cell.X-anchor.X,cell.Y-anchor.Y);
            }
            valid=gridBounds.Contains(preview)
                && !Blocks.Any(b=>b!=moving && b.Cells.IntersectsWith(preview));
            if(Hint!=null)Hint(valid?(moving==null?"Новая витрина":"Перемещение · "+moving.Id)+"  ·  "+preview.Width+" × "+preview.Height:"Выберите свободные клетки внутри сетки.");
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if(e.Button!=MouseButtons.Left)return;
            Focus();
            anchor=CellAt(e.Location);
            if(!gridBounds.Contains(anchor))return;
            moving=At(anchor);
            SelectBlock(moving);
            dragging=true;
            Capture=true;
            UpdatePreview(anchor);
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            var cell=CellAt(e.Location);
            if(dragging)UpdatePreview(cell);
            else Cursor=At(cell)==null?Cursors.Cross:Cursors.SizeAll;
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if(!dragging || e.Button!=MouseButtons.Left)return;
            UpdatePreview(CellAt(e.Location));
            dragging=false;
            Capture=false;
            Invalidate();
            var block=moving;
            moving=null;
            if(!valid)return;
            if(Hint!=null)Hint(block==null?"":"Выбрана витрина "+block.Id);
            if(block==null) {
                if(CreateRequested!=null)CreateRequested(preview);
            } else if(block.Cells!=preview) {
                block.Cells=preview;
                FinishEdit();
            }
        }
        protected override void OnMouseCaptureChanged(EventArgs e) {
            base.OnMouseCaptureChanged(e);
            if(!Capture && dragging) { dragging=false; moving=null; Invalidate(); }
        }

        Rectangle Pixels(Rectangle cells) {
            return new Rectangle((cells.X-gridBounds.X)*Pitch+1,(cells.Y-gridBounds.Y)*Pitch+1,cells.Width*Pitch-2,cells.Height*Pitch-2);
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            var g=e.Graphics;
            var clip=e.ClipRectangle;
            using(var line=new Pen(Theme.Line)) {
                for(int x=Math.Max(0,clip.Left/Pitch)*Pitch;x<=clip.Right;x+=Pitch)g.DrawLine(line,x,clip.Top,x,clip.Bottom);
                for(int y=Math.Max(0,clip.Top/Pitch)*Pitch;y<=clip.Bottom;y+=Pitch)g.DrawLine(line,clip.Left,y,clip.Right,y);
            }
            using(var fill=new SolidBrush(Theme.Tile))
            using(var highlight=new SolidBrush(Theme.Selection))
            using(var outline=new Pen(Theme.Amber,2))
            using(var edge=new Pen(Theme.Edge)) {
                foreach(var b in Blocks) {
                    var rect=Pixels(b.Cells);
                    if(!rect.IntersectsWith(clip))continue;
                    g.FillRectangle(b==Selected?highlight:fill,rect);
                    g.DrawRectangle(b==Selected?outline:edge,rect);
                    TextRenderer.DrawText(g,b.Id,Font,rect,Theme.Text,TextFormatFlags.HorizontalCenter |
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }
            if(dragging) {
                var rect=Pixels(preview);
                Color color=valid?Theme.Teal:Theme.Danger;
                using(var fill=new SolidBrush(Color.FromArgb(65,color)))
                using(var edge=new Pen(color,2)) { g.FillRectangle(fill,rect); g.DrawRectangle(edge,rect); }
            }
        }
    }
}
