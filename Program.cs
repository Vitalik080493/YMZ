using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml.Linq;
using System.Xml;
using System.Diagnostics;

namespace StoreShelf {
    static class Program {
        [STAThread] static void Main() {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            try { Application.Run(new MainForm()); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Ошибка запуска", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }
    // A product code is an identifier, not a number. Never truncate digits.
    static class ProductCode {
        static readonly Regex Pattern = new Regex(@"\A(?:UT-?)?([0-9]{1,8})\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        public static bool TryNormalize(string value, out string code) {
            code=null;
            if(value==null) return false;
            var match=Pattern.Match(value.Trim());
            if(!match.Success) return false;
            code="UT-"+match.Groups[1].Value.PadLeft(8,'0');
            return true;
        }
        // Unexpected legacy identifiers must not be silently deleted or changed.
        public static string PreserveOrNormalize(string value) {
            string code;
            return TryNormalize(value,out code)?code:value.Trim();
        }
    }
    sealed class Shelf {
        public string Id { get; set; }
        public string Comment;
        public override string ToString() { return Id; }
        public List<Product> Codes = new List<Product>();
    }
    sealed class Block {
        public string Id;
        public int X,Y,W,H;
        public Rectangle Cells {
            get { return new Rectangle(X,Y,W,H); }
            set { X=value.X; Y=value.Y; W=value.Width; H=value.Height; }
        }
        public Block Copy() { return new Block { Id=Id, Cells=Cells }; }
        public static Rectangle PlanBounds(IEnumerable<Block> blocks,int columns,int rows) {
            var bounds=new Rectangle(0,0,columns,rows);
            foreach(var b in blocks)bounds=Rectangle.Union(bounds,b.Cells);
            return bounds;
        }
    }
    sealed class DatabaseFile {
        public string Name;
        public Dictionary<string,Shelf> Shelves=new Dictionary<string,Shelf>(StringComparer.OrdinalIgnoreCase);
        public List<Block> Layout;
    }
    sealed class Store {
        public const string DefaultName="ЯМЗ";
        public string Name { get; private set; }
        public readonly List<Block> Blocks = new List<Block>();
        public readonly Dictionary<string,Shelf> Shelves = new Dictionary<string,Shelf>(StringComparer.OrdinalIgnoreCase);
        public readonly string Folder;
        public string DataPath { get { return Path.Combine(Folder, "data.xml"); } }
        public string BackupFolder { get { return Path.Combine(Folder,"backup"); } }
        string PreviousPath { get { return Path.Combine(BackupFolder,"previous.xml"); } }
        public Store() : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"base"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YMZ.StoreShelf")) { }
        internal Store(string folder,string legacyFolder=null) {
            Folder=Path.GetFullPath(folder);
            string source=DataPath;
            try {
                Directory.CreateDirectory(BackupFolder);
                bool firstRun=!File.Exists(DataPath);
                if(firstRun && legacyFolder!=null) {
                    CopyLegacyBackups(legacyFolder);
                    source=Path.Combine(legacyFolder,"data.xml");
                }
                if(firstRun && !File.Exists(source)) {
                    ReplaceDatabase(ReadSeed());
                    WriteAtomic(Snapshot(),DataPath,null,true);
                    return;
                }
                bool migrated;
                var saved=ReadFile(source, out migrated);
                if(saved.Layout==null) {
                    ReplaceDatabase(ReadSeed());
                    Apply(saved.Shelves);
                } else ReplaceDatabase(saved);
                if (migrated) {
                    File.Copy(source,NewBackupPath("before-format-"),false);
                }
                if(firstRun)WriteAtomic(Snapshot(),DataPath,null,true);
                else if(migrated)Save();
            }
            catch(Exception ex) { throw new IOException("Не удалось открыть хранилище базы.\n"+Folder+"\n"+ex.Message,ex); }
        }
        void CopyLegacyBackups(string legacyFolder) {
            string previous=Path.Combine(legacyFolder,"data.xml.bak");
            if(File.Exists(previous))CopyBackupIfMissing(previous,PreviousPath);
            string history=Path.Combine(legacyFolder,"Backups");
            if(Directory.Exists(history))
                foreach(string file in Directory.EnumerateFiles(history,"*.xml"))
                    CopyBackupIfMissing(file,Path.Combine(BackupFolder,Path.GetFileName(file)));
        }
        static void CopyBackupIfMissing(string source,string destination) {
            if(File.Exists(destination))return;
            string tmp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.Copy(source,tmp);
                File.Move(tmp,destination);
            } finally { if(File.Exists(tmp))File.Delete(tmp); }
        }
        string NewBackupPath(string prefix) {
            return Path.Combine(BackupFolder,prefix+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")+".xml");
        }
        static DatabaseFile ReadSeed() {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("StoreShelf.Seed.xml")) {
                if(stream==null)throw new IOException("Не найден встроенный план магазина.");
                var root=XDocument.Load(stream).Root;
                var shelves=ReadShelves(root.Element("Shelves"));
                return new DatabaseFile { Name=(string)root.Attribute("name") ?? DefaultName, Shelves=shelves, Layout=ReadLayout(root.Element("Layout"),shelves) };
            }
        }
        static Dictionary<string,Shelf> ReadShelves(XElement root) {
            if(root == null || root.Name != "Shelves" || root.Elements().Any(e=>e.Name!="Shelf") || HasUnexpectedText(root))
                throw new FormatException("Неверный формат базы. Ожидается XML базы ЯМЗ.");
            var parsed=new Dictionary<string,Shelf>(StringComparer.OrdinalIgnoreCase);
            var originalIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var e in root.Elements("Shelf")) {
                var id=((string)e.Attribute("id") ?? "").Trim();
                if(String.IsNullOrWhiteSpace(id)) throw new FormatException("Витрина без номера.");
                if(!originalIds.Add(id)) throw new FormatException("Повтор номера витрины: "+id);
                id=Normalize(id);
                var codes=e.Elements("Codes").ToList();
                var comments=e.Elements("Comment").ToList();
                if(codes.Count!=1 || comments.Count>1 || e.Elements().Any(x=>x.Name!="Codes" && x.Name!="Comment") ||
                   codes[0].Elements().Any(x=>x.Name!="Code" || x.HasElements) || comments.Any(x=>x.HasElements))
                    throw new FormatException("Повреждена запись витрины: "+id);
                var entry=new Shelf { Id=id, Comment=(string)e.Element("Comment") ?? "", Codes=Product.DistinctCodes(codes[0].Elements("Code").Where(c=>!String.IsNullOrWhiteSpace(c.Value)).Select(Product.FromXml)).ToList() };
                Shelf existing;
                if(parsed.TryGetValue(id,out existing)) {
                    // Старые и новые написания одной витрины: не теряем ни коды, ни комментарии.
                    existing.Codes=Product.DistinctCodes(existing.Codes.Concat(entry.Codes)).ToList();
                    if(!String.IsNullOrWhiteSpace(entry.Comment) && !String.Equals(existing.Comment,entry.Comment,StringComparison.Ordinal))
                        existing.Comment=String.IsNullOrWhiteSpace(existing.Comment)?entry.Comment:existing.Comment+Environment.NewLine+entry.Comment;
                } else parsed.Add(id,entry);
            }
            return parsed;
        }
        static List<Block> ReadLayout(XElement root, Dictionary<string,Shelf> shelves) {
            if(root==null || root.Elements().Any(e=>e.Name!="Block") || HasUnexpectedText(root))
                throw new FormatException("В файле повреждён план витрин.");
            var blocks=new List<Block>();
            var occupied=new HashSet<Point>();
            foreach(var e in root.Elements()) {
                string id=Normalize((string)e.Attribute("id") ?? "");
                var b=new Block { Id=id, X=(int)e.Attribute("x"), Y=(int)e.Attribute("y"), W=(int)e.Attribute("w"), H=(int)e.Attribute("h") };
                if(!shelves.ContainsKey(id) || b.X < -MapGrid.Limit || b.Y < -MapGrid.Limit || b.W<1 || b.H<1 ||
                   (long)b.X+b.W>MapGrid.Limit || (long)b.Y+b.H>MapGrid.Limit)
                    throw new FormatException("Неверная запись на плане: "+id);
                for(int y=b.Y;y<b.Cells.Bottom;y++) for(int x=b.X;x<b.Cells.Right;x++)
                    if(!occupied.Add(new Point(x,y))) throw new FormatException("На плане пересекаются витрины: "+id);
                blocks.Add(b);
            }
            return blocks;
        }
        static bool HasUnexpectedText(XElement element) {
            return element.Nodes().OfType<XText>().Any(t=>!String.IsNullOrWhiteSpace(t.Value));
        }
        public DatabaseFile ReadFile(string path) {
            bool migrated; return ReadFile(path,out migrated);
        }
        DatabaseFile ReadFile(string path,out bool migrated) {
            var settings=new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=50000000 };
            using(var reader=XmlReader.Create(path,settings)) {
                var root=XDocument.Load(reader).Root;
                bool hasPlan=root.Name=="Store";
                if(hasPlan && (root.Elements().Count()!=2 || root.Elements("Layout").Count()!=1 || root.Elements("Shelves").Count()!=1))
                    throw new FormatException("Неверный формат плана и базы.");
                var entries=hasPlan?root.Element("Shelves"):root;
                var parsed=ReadShelves(entries);
                if(!hasPlan && parsed.Count==0)throw new FormatException("В файле нет карточек витрин.");
                migrated=entries.Elements("Shelf").Any(e=> {
                    string id=(string)e.Attribute("id");
                    return !String.Equals(id,Normalize(id),StringComparison.Ordinal) ||
                        e.Element("Codes").Elements("Code").Any(c=>!String.Equals(c.Value,ProductCode.PreserveOrNormalize(c.Value),StringComparison.Ordinal));
                });
                var name=hasPlan?(string)root.Attribute("name"):null;
                if(name!=null)name=ValidateName(name);
                else if(parsed.Count>0) {
                    name=DefaultName;
                    migrated=true;
                }
                return new DatabaseFile { Name=name, Shelves=parsed, Layout=hasPlan?ReadLayout(root.Element("Layout"),parsed):null };
            }
        }
        void Apply(Dictionary<string,Shelf> source) {
            foreach(var pair in source) Shelves[pair.Key]=pair.Value;
        }
        void ReplaceLayout(List<Block> layout) {
            Blocks.Clear();
            Blocks.AddRange(layout);
        }
        void ReplaceDatabase(DatabaseFile data) {
            Name=data.Name;
            Shelves.Clear();
            Apply(data.Shelves);
            ReplaceLayout(data.Layout);
        }
        static XDocument MakeSnapshot(string name,IEnumerable<Shelf> shelves, IEnumerable<Block> blocks) {
            var layout=new XElement("Layout",blocks.Select(b=>new XElement("Block",new XAttribute("id",b.Id),
                new XAttribute("x",b.X),new XAttribute("y",b.Y),new XAttribute("w",b.W),new XAttribute("h",b.H))));
            var entries=new XElement("Shelves", shelves.OrderBy(s=>s.Id).Select(s=>new XElement("Shelf",
                new XAttribute("id",s.Id),new XElement("Comment",s.Comment),new XElement("Codes",s.Codes.Select(c=>c.ToXml())))));
            return new XDocument(new XElement("Store",name==null?null:new XAttribute("name",name),layout,entries));
        }
        public XDocument Snapshot() { return MakeSnapshot(Name,Shelves.Values,Blocks); }
        static string ValidateName(string name) {
            if(String.IsNullOrWhiteSpace(name))throw new FormatException("Введите название базы.");
            return XmlConvert.VerifyXmlChars(name.Trim());
        }
        public void CreateDatabase(string name) {
            if(Name!=null)throw new InvalidOperationException("База уже открыта.");
            var data=new DatabaseFile { Name=ValidateName(name), Layout=new List<Block>() };
            WriteDatabase(MakeSnapshot(data.Name,data.Shelves.Values,data.Layout));
            ReplaceDatabase(data);
        }
        public string RemovalPrompt(Block selected, List<Block> draft) {
            string question="Удалить витрину «"+selected.Id+"»?";
            if(draft.Any(b=>b!=selected && String.Equals(b.Id,selected.Id,StringComparison.OrdinalIgnoreCase)))
                return "Убрать выбранный блок «"+selected.Id+"» с карты? Остальные блоки этой витрины и общая карточка сохранятся.";
            Shelf shelf;
            if(Shelves.TryGetValue(selected.Id,out shelf) && Blocks.Any(b=>String.Equals(b.Id,selected.Id,StringComparison.OrdinalIgnoreCase))) {
                question+="\nПосле сохранения карты удалится карточка витрины. Кодов: "+shelf.Codes.Count+".";
                if(!String.IsNullOrWhiteSpace(shelf.Comment))question+=" Комментарий также удалится.";
                question+="\nПеред удалением программа сохранит копию базы в base/backup.";
            }
            return question;
        }
        public void SaveLayout(List<Block> layout) {
            if(Name==null)throw new InvalidOperationException("Сначала создайте или загрузите базу.");
            var merged=new Dictionary<string,Shelf>(Shelves,StringComparer.OrdinalIgnoreCase);
            var remaining=new HashSet<string>(layout.Select(b=>b.Id),StringComparer.OrdinalIgnoreCase);
            // Only remove cards that lost their last block. Legacy cards can exist off the map.
            bool removed=false;
            foreach(var old in Blocks)
                if(!remaining.Contains(old.Id) && merged.Remove(old.Id))removed=true;
            foreach(var b in layout)
                if(!merged.ContainsKey(b.Id)) merged.Add(b.Id,new Shelf { Id=b.Id, Comment="" });
            var data=new DatabaseFile { Name=Name, Shelves=merged, Layout=layout };
            if(removed) {
                SaveReplacement(data,"before-shelf-delete-");
                return;
            }
            WriteDatabase(MakeSnapshot(Name,merged.Values,layout));
            ReplaceDatabase(data);
        }
        static void WriteAtomic(XDocument document,string path,string backup,bool createOnly=false) {
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    document.Save(stream); stream.Flush(true);
                }
                if(createOnly || !File.Exists(path))File.Move(tmp,path); else File.Replace(tmp,path,backup);
            } finally { if(File.Exists(tmp)) { try { File.Delete(tmp); } catch { } } }
        }
        public void Save() {
            WriteDatabase(Snapshot());
        }
        void WriteDatabase(XDocument data) {
            Directory.CreateDirectory(BackupFolder);
            WriteAtomic(data,DataPath,PreviousPath);
        }
        public void ExportTo(string path) {
            path=Path.GetFullPath(path);
            if(String.Equals(path,DataPath,StringComparison.OrdinalIgnoreCase) || String.Equals(path,PreviousPath,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Выберите отдельный файл для резервной копии.");
            WriteAtomic(Snapshot(),path,null);
        }
        string SaveReplacement(DatabaseFile data,string backupPrefix) {
            Directory.CreateDirectory(BackupFolder);
            string backup=NewBackupPath(backupPrefix);
            WriteAtomic(Snapshot(),backup,null);
            WriteDatabase(MakeSnapshot(data.Name,data.Shelves.Values,data.Layout));
            ReplaceDatabase(data);
            return backup;
        }
        public string DeleteDatabase() {
            return SaveReplacement(new DatabaseFile { Layout=new List<Block>() },"before-delete-");
        }
        public string Import(DatabaseFile incoming) {
            if(incoming.Layout!=null)return SaveReplacement(incoming,"before-import-");
            var cards=new Dictionary<string,Shelf>(Shelves,StringComparer.OrdinalIgnoreCase);
            foreach(var pair in incoming.Shelves)cards[pair.Key]=pair.Value;
            var layout=Blocks.Count>0?new List<Block>(Blocks):ReadSeed().Layout.Where(b=>cards.ContainsKey(b.Id)).ToList();
            return SaveReplacement(new DatabaseFile { Name=Name ?? DefaultName, Shelves=cards, Layout=layout },"before-import-");
        }
        public static string Normalize(string s) {
            s=s.Trim();
            if(s.Length>0 && (s.Length==1 || s[1]=='-') && "VvBbВв".IndexOf(s[0])>=0)
                return "В"+s.Substring(1);
            return s;
        }
    }
    sealed class MapView : Control {
        readonly Store store;
        public string Selected;
        public HashSet<string> Matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool Searching;
        float zoom=1f;
        readonly float[] rowHeights={55,55,55,55,55,55,33,55,55,55,55,55,28,55};
        readonly float[] widths={52,52,52,52,52,52,42,57,52,63,52,52,52,52,52,52,52,52,52,52,52};
        public event Action<string> ShelfClicked;
        readonly TextureBrush grid=Theme.DotGrid();
        public MapView(Store s) { store=s; DoubleBuffered=true; BackColor=Theme.Canvas; ResizeMap(); Cursor=Cursors.Hand; }
        protected override void Dispose(bool disposing) { if(disposing)grid.Dispose();base.Dispose(disposing); }
        float Offset(float[] sizes,int index) {
            if(index<0)return index*sizes[0];
            return sizes.Take(index).Sum()+Math.Max(0,index-sizes.Length)*sizes[sizes.Length-1];
        }
        PointF planOrigin;
        SizeF planSize;
        public void SetZoom(float z) { zoom=z; ResizeMap(); Invalidate(); }
        public void ResizeMap() {
            var bounds=Block.PlanBounds(store.Blocks,widths.Length,rowHeights.Length);
            planOrigin=new PointF(Offset(widths,bounds.Left),Offset(rowHeights,bounds.Top));
            planSize=new SizeF(Offset(widths,bounds.Right)-planOrigin.X,Offset(rowHeights,bounds.Bottom)-planOrigin.Y);
            Size=new Size((int)Math.Ceiling((planSize.Width+28)*zoom),(int)Math.Ceiling((planSize.Height+42)*zoom));
            Invalidate();
        }
        RectangleF Rect(Block b) {
            return RectangleF.FromLTRB(15+Offset(widths,b.X)-planOrigin.X,26+Offset(rowHeights,b.Y)-planOrigin.Y,
                13+Offset(widths,b.Cells.Right)-planOrigin.X,24+Offset(rowHeights,b.Cells.Bottom)-planOrigin.Y);
        }
        public Rectangle BoundsFor(string id) { var b=store.Blocks.FirstOrDefault(x=>x.Id==id); if(b==null)return Rectangle.Empty; var r=Rect(b);return Rectangle.Round(new RectangleF(r.X*zoom,r.Y*zoom,r.Width*zoom,r.Height*zoom)); }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e); var g=e.Graphics;g.ScaleTransform(zoom,zoom);g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var border=new Pen(Theme.Line)) {
                var area=new RectangleF(new PointF(14,25),planSize);g.FillRectangle(grid,area);g.DrawRectangle(border,area.X,area.Y,area.Width,area.Height);
            }
            if(store.Blocks.Count==0) {
                string hint=store.Name==null?"Создайте базу или загрузите сохранённую копию.":"Карта пуста. Добавьте первую витрину в редакторе.";
                using(var brush=new SolidBrush(Theme.Muted))g.DrawString(hint,Font,brush,24,38);
                return;
            }
            using(var font=new Font("Segoe UI",11f,FontStyle.Regular,GraphicsUnit.Pixel)) using(var brush=new SolidBrush(Theme.Muted))g.DrawString("План магазина  /  Выберите витрину",font,brush,14,5);
            foreach(var b in store.Blocks) {
                var r=Rect(b);var s=store.Shelves[b.Id];bool selected=String.Equals(Selected,b.Id,StringComparison.OrdinalIgnoreCase), match=Searching&&Matches.Contains(b.Id);
                Color fill=selected?Theme.Selection:match?Theme.Match:s.Codes.Count>0?Theme.Stock:Theme.Tile;
                Color edge=selected?Theme.Amber:match?Theme.MatchEdge:s.Codes.Count>0?Theme.Teal:Theme.Edge;
                Color text=Theme.Text;
                using(var brush=new SolidBrush(fill))using(var pen=new Pen(edge,selected?2.3f:1f)) {g.FillRectangle(brush,r);g.DrawRectangle(pen,r.X,r.Y,r.Width,r.Height);}
                using(var font=new Font("Segoe UI",b.W>1?15:13,FontStyle.Bold,GraphicsUnit.Pixel))using(var brush=new SolidBrush(text))using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap}) {
                    bool hasDetails=s.Codes.Count>0 || !String.IsNullOrWhiteSpace(s.Comment);
                    var label=hasDetails?new RectangleF(r.X+1,r.Y+2,r.Width-2,r.Height-17):r;g.DrawString(b.Id,font,brush,label,fmt);
                    if(hasDetails) using(var small=new Font("Segoe UI",11,FontStyle.Regular,GraphicsUnit.Pixel))g.DrawString(s.Codes.Count>0?s.Codes.Count.ToString()+" шт.":"комм.",small,brush,new RectangleF(r.X,r.Bottom-17,r.Width,15),fmt);
                }
            }
        }
        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e);if(e.Button!=MouseButtons.Left)return;var p=new PointF(e.X/zoom,e.Y/zoom);var b=store.Blocks.FirstOrDefault(x=>Rect(x).Contains(p));if(b!=null && ShelfClicked!=null)ShelfClicked(b.Id); }
    }
    sealed class MainForm : Form {
        readonly Store store;
        readonly Inventory inventory;
        readonly MapView map;
        readonly Panel mapHost=new Panel();
        readonly TextBox search=new TextBox(), comment=new TextBox(), add=new TextBox();
        readonly ListBox results=new ListBox();
        readonly DataGridView codes=new DataGridView();
        readonly ActionButton loadDetails=new ActionButton{Icon=ButtonIcon.Load};
        readonly ActionButton undoAdd=new ActionButton{Icon=ButtonIcon.Undo,Enabled=false};
        Shelf lastAddShelf;
        readonly HashSet<Product> lastAdded=new HashSet<Product>();
        readonly ActionButton editProduct=new ActionButton{Icon=ButtonIcon.Edit,Enabled=false};
        readonly Label stats=new Label(), shelfTitle=new Label(), count=new Label(), state=new Label();
        readonly ActionButton save=new ActionButton{Icon=ButtonIcon.Save}, addButton=new ActionButton{Icon=ButtonIcon.Add}, delete=new ActionButton{Icon=ButtonIcon.Delete}, copy=new ActionButton{Icon=ButtonIcon.Copy};
        readonly ActionButton createDatabase,editLayout,exportDatabase,deleteDatabase;
        readonly Label databaseTitle=new Label();
        readonly Timer autosave=new Timer();
        string current; bool loading, dirty;
        readonly ToolTip shortcuts=new ToolTip();
        static Label LabelOf(string text) { return new Label{Text=text,AutoSize=true,ForeColor=Theme.Text,Margin=new Padding(0,5,0,3)}; }
        static void SetButton(Button b,string text,Action action,bool primary) { b.Text=text;b.AutoSize=true;b.AutoSizeMode=AutoSizeMode.GrowAndShrink;b.MinimumSize=new Size(0,32);b.Margin=new Padding(0,3,6,3);Theme.ButtonColors(b,primary);b.Padding=new Padding(7,0,7,0);b.Click+=(s,e)=>action(); }
        ActionButton AddShortcut(FlowLayoutPanel rail,ButtonIcon icon,string label,Action action) {
            var button=new ActionButton { Icon=icon,AccessibleName=label,Font=new Font("Segoe UI",13),Size=new Size(42,43),Margin=new Padding(0,0,0,3) };
            Theme.ButtonColors(button,false);
            button.FlatAppearance.BorderSize=0;
            button.ForeColor=icon==ButtonIcon.Search?Theme.Teal:Theme.Text;
            button.Click+=(s,e)=>action();
            shortcuts.SetToolTip(button,label);
            rail.Controls.Add(button);
            return button;
        }
        protected override void Dispose(bool disposing) {
            if(disposing) { shortcuts.Dispose();autosave.Dispose(); }
            base.Dispose(disposing);
        }
        static FlowLayoutPanel Flow() { return new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Margin=Padding.Empty}; }
        public MainForm() : this(new Store()) { }
        internal MainForm(Store store) {
            this.store=store;
            inventory=new Inventory(store.Folder);
            Font=new Font("Segoe UI",10); MinimumSize=new Size(850,650);Size=new Size(1500,920);StartPosition=FormStartPosition.CenterScreen;Theme.FormColors(this);
            var shell=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,RowCount=1 };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,48));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            Controls.Add(shell);
            var rail=new FlowLayoutPanel { Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Margin=Padding.Empty,Padding=new Padding(3,10,0,0),BackColor=Theme.Panel };
            shell.Controls.Add(rail,0,0);
            var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12,9,10,6),Margin=Padding.Empty};root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.Absolute,27));shell.Controls.Add(root,1,0);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            databaseTitle.Font=new Font("Segoe UI",19,FontStyle.Bold);databaseTitle.ForeColor=Theme.Text;
            databaseTitle.AutoEllipsis=true;databaseTitle.Dock=DockStyle.Top;databaseTitle.Height=38;databaseTitle.UseMnemonic=false;
            root.Controls.Add(databaseTitle,0,0);
            AddShortcut(rail,ButtonIcon.Search,"Найти витрину",()=>search.Focus());
            createDatabase=AddShortcut(rail,ButtonIcon.Add,"Создать базу",CreateDatabase);
            exportDatabase=AddShortcut(rail,ButtonIcon.Save,"Сохранить базу",Export);
            AddShortcut(rail,ButtonIcon.Load,"Загрузить базу",Import);
            editLayout=AddShortcut(rail,ButtonIcon.Edit,"Редактировать витрины",EditLayout);
            AddShortcut(rail,ButtonIcon.Folder,"Папка базы",OpenDataFolder);
            deleteDatabase=AddShortcut(rail,ButtonIcon.Delete,"Удалить базу",DeleteDatabase);
            deleteDatabase.ForeColor=Theme.Danger;
            var split=new SplitContainer{Dock=DockStyle.Fill,FixedPanel=FixedPanel.Panel2,SplitterWidth=7,BackColor=Theme.Line}; root.Controls.Add(split,0,1);Shown+=(s,e)=>{if(split.Width>750){split.SplitterDistance=Math.Max(400,split.Width-Math.Max(340,(int)(split.Width*.30)));split.Panel1MinSize=400;split.Panel2MinSize=320;}};
            var left=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=5,Padding=new Padding(0,0,8,0),BackColor=Theme.Window};left.RowStyles.Add(new RowStyle(SizeType.AutoSize));left.RowStyles.Add(new RowStyle(SizeType.AutoSize));left.RowStyles.Add(new RowStyle(SizeType.AutoSize));left.RowStyles.Add(new RowStyle(SizeType.Percent,100));left.RowStyles.Add(new RowStyle(SizeType.AutoSize));split.Panel1.Controls.Add(left);
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            left.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            left.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var searchLabel=LabelOf("Поиск по коду товара, номеру витрины или комментарию");
            left.Controls.Add(searchLabel,0,0);left.SetColumnSpan(searchLabel,3);
            search.Dock=DockStyle.Fill;search.Margin=new Padding(0,4,5,0);search.TextChanged+=(s,e)=>RefreshSearch();search.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter&&results.Items.Count>0){SelectShelf(((Shelf)results.Items[0]).Id,true);e.SuppressKeyPress=true;}};left.Controls.Add(search,0,1);
            var clear=new ActionButton();
            SetButton(clear,"Сброс",()=>search.Clear(),false);
            clear.AutoSize=false;
            clear.MinimumSize=Size.Empty;
            clear.Anchor=AnchorStyles.Top|AnchorStyles.Left;
            clear.Margin=new Padding(0,search.Margin.Top,6,3);
            left.Controls.Add(clear,1,1);
            Action alignReset=()=>clear.Size=new Size(clear.GetPreferredSize(Size.Empty).Width,search.Height);
            search.SizeChanged+=(s,e)=>alignReset();
            clear.FontChanged+=(s,e)=>alignReset();
            alignReset();
            var zoom=new ZoomBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=90,Margin=new Padding(3,4,0,0)};zoom.Items.AddRange(new object[]{"60%","75%","90%","100%","125%","150%"});zoom.FlatStyle=FlatStyle.Flat;Theme.Input(zoom);zoom.SelectedIndex=2;left.Controls.Add(zoom,2,1);
            var resultPanel=new Panel{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink};results.Height=90;results.Dock=DockStyle.Top;results.DisplayMember="Id";results.Visible=false;results.SelectedIndexChanged+=(s,e)=>{if(!loading && results.SelectedItem!=null)SelectShelf(((Shelf)results.SelectedItem).Id,true);};resultPanel.Controls.Add(results);left.Controls.Add(resultPanel,0,2);left.SetColumnSpan(resultPanel,3);
            mapHost.Dock=DockStyle.Fill;mapHost.AutoScroll=true;mapHost.BackColor=Theme.Canvas;map=new MapView(store);mapHost.Controls.Add(map);map.SetZoom(.9f);map.ShelfClicked+=id=>SelectShelf(id,false);zoom.SelectedIndexChanged+=(s,e)=>{map.SetZoom(Int32.Parse(zoom.Text.TrimEnd('%'))/100f);if(current!=null)Reveal(current);};left.Controls.Add(mapHost,0,3);left.SetColumnSpan(mapHost,3);
            var legend=Flow();
            AddLegend(legend,Theme.Amber,"Выбрана");
            AddLegend(legend,Theme.Teal,"Есть товары");
            AddLegend(legend,Theme.MatchEdge,"Найдено");
            left.Controls.Add(legend,0,4);left.SetColumnSpan(legend,3);
            var right=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=11,Padding=new Padding(14,8,12,8),BackColor=Theme.Panel};
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int h in new[]{44,26,27,105,-1,28,0,-1,26,76,-1})
                right.RowStyles.Add(h<0?new RowStyle(SizeType.AutoSize):h==0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
            split.Panel2.Controls.Add(right);
            shelfTitle.Text="Выберите витрину";shelfTitle.Font=new Font("Segoe UI",18,FontStyle.Bold);shelfTitle.Dock=DockStyle.Fill;shelfTitle.ForeColor=Theme.Text;right.Controls.Add(shelfTitle,0,0);count.Dock=DockStyle.Fill;count.ForeColor=Theme.Muted;right.Controls.Add(count,0,1);
            right.Controls.Add(LabelOf("Комментарий / группы товаров"),0,2);comment.Multiline=true;comment.ScrollBars=ScrollBars.Vertical;comment.Dock=DockStyle.Fill;comment.TextChanged+=(s,e)=>{if(!loading&&current!=null){store.Shelves[current].Comment=comment.Text;Changed();}};right.Controls.Add(comment,0,3);SetButton(save,"Сохранить комментарий",()=>{if(Persist())RefreshSearch();},true);save.Anchor=AnchorStyles.Left;right.Controls.Add(save,0,4);
            right.Controls.Add(LabelOf("Товары витрины"),0,5);
            ConfigureProductGrid();
            right.Controls.Add(codes,0,6);
            var codeActions=Flow();
            SetButton(copy,"Копировать",Copy,false);SetButton(delete,"Удалить",DeleteCodes,false);
            SetButton(loadDetails,"Подгрузить данные",ReloadDetails,false);
            SetButton(editProduct,"Редактировать",EditProduct,false);
            codeActions.Controls.AddRange(new Control[]{copy,editProduct,delete,loadDetails});
            right.Controls.Add(codeActions,0,7);
            right.Controls.Add(LabelOf("Добавить коды (например, 1130 или UT-00001130)"),0,8);add.Multiline=true;add.ScrollBars=ScrollBars.Vertical;add.Dock=DockStyle.Fill;right.Controls.Add(add,0,9);SetButton(addButton,"Добавить коды",AddCodes,true);
            SetButton(undoAdd,"Отменить добавление",UndoLastAdd,false);
            var addActions=Flow();addActions.Controls.AddRange(new Control[]{addButton,undoAdd});right.Controls.Add(addActions,0,10);
            var footer=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2};footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));stats.AutoSize=true;state.AutoSize=true;stats.ForeColor=Theme.Muted;state.ForeColor=Theme.Muted;footer.Controls.Add(stats,0,0);footer.Controls.Add(state,1,0);root.Controls.Add(footer,0,2);
            autosave.Interval=850;autosave.Tick+=(s,e)=>{autosave.Stop();if(Persist())RefreshSearch();};FormClosing+=(s,e)=>{autosave.Stop();if(!String.IsNullOrWhiteSpace(add.Text)){var answer=MessageBox.Show("В поле ввода остались коды. Добавить их перед выходом?","Ввод кодов",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);if(answer==DialogResult.Cancel){e.Cancel=true;return;}if(answer==DialogResult.Yes){AddCodes();if(!String.IsNullOrWhiteSpace(add.Text)){e.Cancel=true;return;}}}if(!Persist())e.Cancel=true;};
            foreach(var input in new Control[]{search,results,comment,add})Theme.Input(input);
            Theme.NativeFrame(mapHost);
            zoom.DrawMode=DrawMode.OwnerDrawFixed;zoom.DrawItem+=Theme.DrawRow;
            results.DrawMode=DrawMode.OwnerDrawFixed;results.ItemHeight=results.Font.Height+6;
            results.DrawItem+=Theme.DrawRow;
            EnableDetails(false);UpdateStats();state.Text="Данные хранятся на этом компьютере";
        }
        static void AddLegend(FlowLayoutPanel row,Color color,string text) {
            row.Controls.Add(new Panel { BackColor=color,Size=new Size(12,12),Margin=new Padding(3,8,5,0) });
            row.Controls.Add(new Label { Text=text,AutoSize=true,ForeColor=Theme.Muted,Margin=new Padding(0,4,14,0) });
        }
        void ConfigureProductGrid() {
            codes.Dock=DockStyle.Fill;
            codes.ReadOnly=true;codes.AllowUserToAddRows=false;codes.AllowUserToDeleteRows=false;
            codes.AllowUserToResizeRows=false;codes.RowHeadersVisible=false;
            codes.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            codes.SelectionChanged+=(s,e)=>editProduct.Enabled=current!=null && codes.SelectedRows.Count==1;
            codes.BackgroundColor=Theme.Field;codes.GridColor=Theme.Line;
            codes.EnableHeadersVisualStyles=false;
            codes.ColumnHeadersDefaultCellStyle.BackColor=Theme.Panel;
            codes.ColumnHeadersDefaultCellStyle.ForeColor=Theme.Text;
            codes.ColumnHeadersDefaultCellStyle.SelectionBackColor=Theme.Panel;
            codes.ColumnHeadersDefaultCellStyle.SelectionForeColor=Theme.Text;
            codes.DefaultCellStyle.BackColor=Theme.Field;codes.DefaultCellStyle.ForeColor=Theme.Text;
            codes.DefaultCellStyle.SelectionBackColor=Theme.Stock;codes.DefaultCellStyle.SelectionForeColor=Theme.Text;
            codes.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            codes.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            codes.Columns.Add(new DataGridViewTextBoxColumn { Name="Code",HeaderText="Код",MinimumWidth=108,FillWeight=100 });
            codes.Columns.Add(new DataGridViewTextBoxColumn { Name="ProductName",HeaderText="Наименование",MinimumWidth=110,FillWeight=190 });
            codes.Columns.Add(new DataGridViewTextBoxColumn { Name="Article",HeaderText="Артикул",MinimumWidth=78,FillWeight=100 });
            foreach(DataGridViewColumn column in codes.Columns)column.SortMode=DataGridViewColumnSortMode.NotSortable;
            codes.RowTemplate.Height=Font.Height+7;
            Theme.NativeFrame(codes);
        }
        void EnableDetails(bool value) { comment.Enabled=save.Enabled=add.Enabled=addButton.Enabled=delete.Enabled=copy.Enabled=codes.Enabled=value;loadDetails.Enabled=value && current!=null && store.Shelves[current].Codes.Count>0; }
        void Changed(){dirty=true;state.Text="Есть изменения…";autosave.Stop();autosave.Start();map.Invalidate();}
        bool Persist(){if(!dirty)return true;try{store.Save();dirty=false;state.Text="Сохранено в "+DateTime.Now.ToString("HH:mm:ss");return true;}catch(Exception ex){state.Text="Не сохранено";MessageBox.Show("Не удалось сохранить данные:\n"+ex.Message,"Ошибка записи",MessageBoxButtons.OK,MessageBoxIcon.Error);return false;}}
        void UpdateStats(){
            stats.Text=store.Shelves.Count+" витрин  |  "+store.Shelves.Values.Sum(s=>s.Codes.Count)+" кодов по витринам";
            bool active=store.Name!=null;
            databaseTitle.Text=active?"База «"+store.Name+"»":"База не открыта";
            Text="Карта товаров — "+databaseTitle.Text+" · v0.10.4";
            createDatabase.Visible=!active;
            deleteDatabase.Visible=editLayout.Enabled=exportDatabase.Enabled=active;
        }
        void RefreshSearch(){string q=Store.Normalize(search.Text);string raw=search.Text.Trim();string full;ProductCode.TryNormalize(raw,out full);bool active=q.Length>0;var matches=active?store.Shelves.Values.Where(s=>s.Id.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0||s.Comment.IndexOf(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0||s.Codes.Any(c=>c.Code.IndexOf(raw,StringComparison.OrdinalIgnoreCase)>=0||String.Equals(c.Code,full,StringComparison.OrdinalIgnoreCase))).OrderByDescending(s=>s.Codes.Any(c=>String.Equals(c.Code,full??raw,StringComparison.OrdinalIgnoreCase))).ThenBy(s=>s.Id).ToList():new List<Shelf>();map.Searching=active;map.Matches=new HashSet<string>(matches.Select(s=>s.Id),StringComparer.OrdinalIgnoreCase);loading=true;results.BeginUpdate();results.Items.Clear();foreach(var s in matches)results.Items.Add(s);results.EndUpdate();results.Visible=active&&matches.Count>0;loading=false;map.Invalidate();if(active)state.Text=matches.Count==0?"Ничего не найдено":"Найдено витрин: "+matches.Count;else if(!dirty)state.Text="Готово";}
        void Reveal(string id){var r=map.BoundsFor(id);if(r.IsEmpty)return;mapHost.AutoScrollPosition=new Point(Math.Max(0,r.X-mapHost.ClientSize.Width/2+r.Width/2),Math.Max(0,r.Y-mapHost.ClientSize.Height/2+r.Height/2));}
        void SelectShelf(string id,bool reveal){if(current!=id){if(!String.IsNullOrWhiteSpace(add.Text)){var answer=MessageBox.Show("Есть невнесённые коды. Добавить их в "+current+" перед переходом?\nДа — добавить, Нет — очистить, Отмена — остаться.","Ввод кодов",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);if(answer==DialogResult.Cancel)return;if(answer==DialogResult.Yes){AddCodes();if(!String.IsNullOrWhiteSpace(add.Text))return;}else add.Clear();}if(!Persist())return;current=id;loading=true;shelfTitle.Text="Витрина "+id;comment.Text=store.Shelves[id].Comment;loading=false;EnableDetails(true);RefreshCodes(true);}map.Selected=id;map.Invalidate();if(reveal)Reveal(id);}
        bool FetchDetails(List<Product> products,bool force,out int found,out string error) {
            found=0;error=null;
            if(products.Count==0)return false;
            Dictionary<string,ProductDetails> lookup;
            try { lookup=inventory.Load(force); }
            catch(Exception ex) { error=ex.Message;return false; }
            bool changed=false;
            foreach(var p in products) {
                ProductDetails details;
                if(lookup.TryGetValue(p.Code,out details))found++;
                else if(p.Details!=null && p.Details.Manual)continue;
                else details=ProductDetails.Empty;
                if(p.Details==null || p.Details.Manual || p.Details.Name!=details.Name || p.Details.Article!=details.Article) {
                    p.Details=details;changed=true;
                }
            }
            return changed;
        }
        void RefreshCodes(bool fillMissing=false) {
            var products=store.Shelves[current].Codes;
            if(fillMissing) {
                int found;string error;
                if(FetchDetails(products.Where(p=>p.Details==null).ToList(),false,out found,out error)) { Changed();Persist(); }
                if(error!=null)state.Text=error;
            }
            codes.Rows.Clear();
            foreach(var p in products) {
                var details=p.Details ?? ProductDetails.Empty;
                int index=codes.Rows.Add(p.Code,details.Name,details.Article);
                codes.Rows[index].Tag=p;
            }
            codes.ClearSelection();
            loadDetails.Enabled=products.Count>0;
            count.Text="Товарных кодов: "+products.Count;
            UpdateStats();map.Invalidate();
        }
        void ReloadDetails() {
            if(current==null)return;
            var products=store.Shelves[current].Codes;
            int found;string error;
            bool changed=FetchDetails(products,true,out found,out error);
            if(error!=null) {
                MessageBox.Show(this,error,"Не удалось подгрузить данные",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                return;
            }
            if(changed)Changed();
            RefreshCodes();
            if(Persist())state.Text="Найдено в Остатках: "+found+" из "+products.Count;
        }
        void AddCodes(){
            if(current==null)return;
            var shelf=store.Shelves[current];
            var entries=Regex.Split(add.Text.Trim(),@"[\s,;]+").Where(x=>x.Length>0).ToArray();
            if(entries.Length==0)return;
            var normalized=new List<string>();
            var invalid=new List<string>();
            foreach(var entry in entries) {
                string code;
                if(ProductCode.TryNormalize(entry,out code))normalized.Add(code);
                else invalid.Add(entry);
            }
            // Validate the entire batch before modifying the shelf.
            if(invalid.Count>0) {
                MessageBox.Show("Некорректные коды: "+String.Join(", ",invalid.Take(10))+ (invalid.Count>10?" …":"")+
                    "\nВведите от 1 до 8 цифр, например 1130 или UT-00001130.\nСписок не добавлен. Исправьте ввод и повторите.",
                    "Проверка кодов",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                return;
            }
            var existing=new HashSet<string>(shelf.Codes.Select(p=>p.Code),StringComparer.OrdinalIgnoreCase);
            var added=normalized.Where(code=>existing.Add(code)).Select(code=>new Product { Code=code }).ToList();
            int found;string error;
            FetchDetails(added,false,out found,out error);
            int n=added.Count;
            if(n>0) {
                if(!SaveProductList(shelf,shelf.Codes.Concat(added).ToList()))return;
                lastAddShelf=shelf;
                lastAdded.Clear();
                lastAdded.UnionWith(added);
                UpdateUndoButton();
                RefreshCodes();
            } else if(!Persist())return;
            add.Clear();RefreshSearch();state.Text="Добавлено: "+n+"; повторов: "+(entries.Length-n);
            if(error!=null)state.Text+=". "+error;
        }
        bool SaveProductList(Shelf shelf,List<Product> updated) {
            var previous=shelf.Codes;
            shelf.Codes=updated;
            try { store.Save(); }
            catch(Exception ex) {
                shelf.Codes=previous;
                MessageBox.Show(this,ex.Message,"Не удалось сохранить коды",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return false;
            }
            autosave.Stop();
            dirty=false;
            return true;
        }
        void UpdateUndoButton() {
            if(lastAdded.Count==0)lastAddShelf=null;
            undoAdd.Enabled=lastAddShelf!=null;
            undoAdd.Text=lastAddShelf==null?"Отменить добавление":"Отменить · "+lastAddShelf.Id;
            shortcuts.SetToolTip(undoAdd,lastAddShelf==null?"":"Отменить добавление на витрину "+lastAddShelf.Id+" · кодов: "+lastAdded.Count);
        }
        void UndoLastAdd() {
            var shelf=lastAddShelf;
            if(shelf==null)return;
            var remaining=shelf.Codes.Where(p=>!lastAdded.Contains(p)).ToList();
            int removed=shelf.Codes.Count-remaining.Count;
            if(!SaveProductList(shelf,remaining))return;
            lastAdded.Clear();
            UpdateUndoButton();
            if(current==shelf.Id)RefreshCodes();
            else UpdateStats();
            RefreshSearch();
            state.Text="Добавление отменено · "+shelf.Id+" · убрано кодов: "+removed;
        }
        string[] SelectedCodes() {
            return codes.SelectedRows.Cast<DataGridViewRow>().OrderBy(r=>r.Index).Select(r=>(string)r.Cells["Code"].Value).ToArray();
        }
        void EditProduct() {
            if(current==null || codes.SelectedRows.Count!=1 || !Persist())return;
            var row=codes.SelectedRows[0];
            var product=(Product)row.Tag;
            var previous=product.Details;
            var details=previous ?? ProductDetails.Empty;
            using(var dialog=new Form { Text="Редактировать товар · "+product.Code,Font=Font,ClientSize=new Size(500,192),
                FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
                MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false }) {
                var fields=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=5 };
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                for(int i=0;i<5;i++)fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var name=new TextBox { Dock=DockStyle.Fill,Text=details.Name,AccessibleName="Наименование" };
                var article=new TextBox { Dock=DockStyle.Fill,Text=details.Article,AccessibleName="Артикул" };
                var saveProduct=new ActionButton { Text="Сохранить",Icon=ButtonIcon.Save,AutoSize=true };
                var cancel=new ActionButton { Text="Отмена",AutoSize=true,DialogResult=DialogResult.Cancel };
                Theme.NameDialog(dialog,name,saveProduct,cancel);
                Theme.Input(article);
                fields.Controls.Add(LabelOf("Наименование"),0,0);
                fields.Controls.Add(name,0,1);
                fields.Controls.Add(LabelOf("Артикул"),0,2);
                fields.Controls.Add(article,0,3);
                var actions=Flow();
                actions.Controls.AddRange(new Control[]{saveProduct,cancel});
                fields.Controls.Add(actions,0,4);
                dialog.Controls.Add(fields);
                dialog.AcceptButton=saveProduct;
                dialog.CancelButton=cancel;
                dialog.ActiveControl=name;
                saveProduct.Click+=(s,e)=> {
                    var edited=new ProductDetails(name.Text.Trim(),article.Text.Trim(),true);
                    if(edited.Name!=details.Name || edited.Article!=details.Article) {
                        product.Details=edited;
                        try { store.Save(); }
                        catch(Exception ex) {
                            product.Details=previous;
                            MessageBox.Show(dialog,ex.Message,"Не удалось сохранить товар",MessageBoxButtons.OK,MessageBoxIcon.Error);
                            return;
                        }
                        row.Cells["ProductName"].Value=edited.Name;
                        row.Cells["Article"].Value=edited.Article;
                    }
                    dialog.DialogResult=DialogResult.OK;
                };
                if(dialog.ShowDialog(this)==DialogResult.OK)state.Text="Сохранено · "+product.Code;
            }
        }
        void DeleteCodes(){
            var selected=new HashSet<string>(SelectedCodes(),StringComparer.OrdinalIgnoreCase);
            if(current==null || selected.Count==0)return;
            if(MessageBox.Show("Удалить выбранные коды ("+selected.Count+") из "+current+"?","Подтверждение",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
            var shelf=store.Shelves[current];
            if(!SaveProductList(shelf,shelf.Codes.Where(p=>!selected.Contains(p.Code)).ToList()))return;
            if(lastAddShelf==shelf) { lastAdded.IntersectWith(shelf.Codes);UpdateUndoButton(); }
            RefreshCodes();RefreshSearch();
        }
        void Copy(){if(current==null)return;var list=SelectedCodes();if(list.Length==0)list=store.Shelves[current].Codes.Select(p=>p.Code).ToArray();if(list.Length>0)Clipboard.SetText(String.Join(Environment.NewLine,list));}
        bool PrepareDatabaseAction() {
            if(!String.IsNullOrWhiteSpace(add.Text)) {
                var answer=MessageBox.Show("В поле ввода остались коды. Добавить их перед операцией с базой?\nДа — добавить, Нет или Отмена — вернуться к редактированию.","Ввод кодов",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
                if(answer==DialogResult.Cancel)return false;
                if(answer==DialogResult.Yes){AddCodes();if(!String.IsNullOrWhiteSpace(add.Text))return false;}
                else return false; // Не теряем черновик: пользователь может очистить его сам.
            }
            autosave.Stop();return Persist();
        }
        void EditLayout() {
            if(!PrepareDatabaseAction())return;
            using(var editor=new MapEditor(store)) {
                if(editor.ShowDialog(this)!=DialogResult.OK)return;
            }
            if(lastAddShelf!=null && !store.Shelves.ContainsKey(lastAddShelf.Id)) {
                lastAdded.Clear();
                UpdateUndoButton();
            }
            if(current!=null && !store.Shelves.ContainsKey(current))ClearShelf();
            map.ResizeMap();
            UpdateStats();
            RefreshSearch();
            if(current!=null)Reveal(current);
            state.Text="Карта сохранена";
        }
        void Export(){
            using(var d=new SaveFileDialog{InitialDirectory=store.Folder,RestoreDirectory=true,Filter="База XML (*.xml)|*.xml",DefaultExt="xml",AddExtension=true,OverwritePrompt=true,FileName="База-"+DateTime.Now.ToString("yyyy-MM-dd-HHmmss")+".xml"}) {
                if(d.ShowDialog()!=DialogResult.OK || !PrepareDatabaseAction())return;
                try{store.ExportTo(d.FileName);state.Text="База сохранена";MessageBox.Show("База сохранена:\n"+d.FileName,"Экспорт базы",MessageBoxButtons.OK,MessageBoxIcon.Information);}
                catch(Exception ex){MessageBox.Show(ex.Message,"Ошибка экспорта",MessageBoxButtons.OK,MessageBoxIcon.Error);}
            }
        }
        void ClearShelf() {
            current=map.Selected=null;
            comment.Clear();
            add.Clear();
            codes.Rows.Clear();
            count.Text="";
            shelfTitle.Text="Выберите витрину";
            EnableDetails(false);
        }
        void RefreshDatabaseView() {
            lastAdded.Clear();
            UpdateUndoButton();
            autosave.Stop();
            dirty=false;
            if(current!=null && store.Shelves.ContainsKey(current)) {
                loading=true;
                comment.Text=store.Shelves[current].Comment;
                loading=false;
                RefreshCodes(true);
            } else {
                ClearShelf();
                mapHost.AutoScrollPosition=Point.Empty;
            }
            map.ResizeMap();
            UpdateStats();
            RefreshSearch();
        }
        void CreateDatabase() {
            using(var dialog=new Form { Text="Создать базу",Font=Font,ClientSize=new Size(380,120),
                FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
                MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false }) {
                var name=new TextBox { Left=12,Top=36,Width=356 };
                var create=new ActionButton { Text="Создать",AutoSize=true,Left=185,Top=78,Enabled=false };
                var cancel=new ActionButton { Text="Отмена",AutoSize=true,Left=280,Top=78,DialogResult=DialogResult.Cancel };
                name.TextChanged+=(s,e)=>create.Enabled=!String.IsNullOrWhiteSpace(name.Text);
                create.Click+=(s,e)=> {
                    try { store.CreateDatabase(name.Text);dialog.DialogResult=DialogResult.OK; }
                    catch(Exception ex) { MessageBox.Show(dialog,ex.Message,"Не удалось создать базу",MessageBoxButtons.OK,MessageBoxIcon.Error); }
                };
                dialog.Controls.AddRange(new Control[]{ new Label { Text="Название базы",AutoSize=true,Left=12,Top=12 },name,create,cancel });
                Theme.NameDialog(dialog,name,create,cancel);
                dialog.AcceptButton=create;
                dialog.CancelButton=cancel;
                dialog.ActiveControl=name;
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            }
            search.Clear();
            RefreshDatabaseView();
            state.Text="База создана";
        }
        void DeleteDatabase() {
            string question="Удалить базу «"+store.Name+"» со всеми витринами, кодами и комментариями? Перед удалением программа сохранит резервную копию.";
            if(!String.IsNullOrWhiteSpace(add.Text))question+="\nТекст в поле добавления кодов будет очищен.";
            if(MessageBox.Show(this,question,"Удалить базу",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            string backup;
            try { backup=store.DeleteDatabase(); }
            catch(Exception ex) { MessageBox.Show(this,ex.Message,"Не удалось удалить базу",MessageBoxButtons.OK,MessageBoxIcon.Error);return; }
            search.Clear();
            RefreshDatabaseView();
            state.Text="База удалена";
            MessageBox.Show(this,"База удалена. Чтобы восстановить её, нажмите «Загрузить базу» и выберите файл:\n"+backup,
                "Резервная копия",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        void Import(){
            using(var d=new OpenFileDialog{InitialDirectory=store.Folder,RestoreDirectory=true,Filter="База XML (*.xml)|*.xml|Все файлы (*.*)|*.*",CheckFileExists=true,Multiselect=false}) {
                if(d.ShowDialog()!=DialogResult.OK)return;
                DatabaseFile incoming;
                try {
                    incoming=store.ReadFile(d.FileName);
                    if(incoming.Layout==null && store.Blocks.Count>0 && !incoming.Shelves.Keys.Any(id=>store.Blocks.Any(b=>String.Equals(b.Id,id,StringComparison.OrdinalIgnoreCase))))
                        throw new FormatException("В базе нет ни одной витрины текущего плана.");
                } catch(Exception ex){MessageBox.Show("База не изменена.\n"+ex.Message,"Ошибка чтения",MessageBoxButtons.OK,MessageBoxIcon.Error);return;}
                string question="Витрин в файле: "+incoming.Shelves.Count+". Кодов: "+incoming.Shelves.Values.Sum(s=>s.Codes.Count)+".\n\n";
                if(incoming.Layout!=null)question+="Карта, карточки и коды из файла полностью заменят текущую базу.";
                else {
                    question+="Это файл старого формата. Карточки из файла обновятся, остальные сохранятся.";
                    if(store.Blocks.Count==0)question+=" Для знакомых витрин будет использовано расположение из исходной карты.";
                    question+=" Карточки вне плана будут доступны через поиск.";
                }
                question+=" Перед загрузкой будет создана резервная копия.";
                if(MessageBox.Show(question+"\n\nЗагрузить базу?","Загрузка базы",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                if(!PrepareDatabaseAction())return;
                string backup;
                try{backup=store.Import(incoming);}
                catch(Exception ex){MessageBox.Show("Не удалось загрузить базу:\n"+ex.Message,"Ошибка импорта",MessageBoxButtons.OK,MessageBoxIcon.Error);return;}
                RefreshDatabaseView();state.Text="База загружена";
                MessageBox.Show("База загружена. Предыдущая база сохранена:\n"+backup,"Импорт базы",MessageBoxButtons.OK,MessageBoxIcon.Information);
            }
        }
        void OpenDataFolder(){
            try{Directory.CreateDirectory(store.Folder);Process.Start(new ProcessStartInfo("explorer.exe","\""+store.Folder+"\""){UseShellExecute=true});}
            catch(Exception ex){MessageBox.Show(ex.Message,"Ошибка открытия папки",MessageBoxButtons.OK,MessageBoxIcon.Error);}
        }
    }
}
