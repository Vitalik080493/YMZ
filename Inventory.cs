using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace StoreShelf {
    sealed class ProductDetails {
        public readonly string Name,Article;
        public readonly bool Manual;
        public static readonly ProductDetails Empty=new ProductDetails("","");
        public ProductDetails(string name,string article,bool manual=false) { Name=name;Article=article;Manual=manual; }
    }

    sealed class Product {
        public string Code;
        public ProductDetails Details;
        public XElement ToXml() {
            var element=new XElement("Code",Code);
            if(Details!=null) {
                element.SetAttributeValue("name",Details.Name);
                element.SetAttributeValue("article",Details.Article);
                if(Details.Manual)element.SetAttributeValue("manual",true);
            }
            return element;
        }
        public static IEnumerable<Product> DistinctCodes(IEnumerable<Product> products) {
            var byCode=new Dictionary<string,Product>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in products) {
                Product existing;
                if(byCode.TryGetValue(item.Code,out existing)) {
                    if(existing.Details==null)existing.Details=item.Details;
                } else {
                    byCode.Add(item.Code,item);
                    yield return item;
                }
            }
        }
        public static Product FromXml(XElement element) {
            return new Product { Code=ProductCode.PreserveOrNormalize(element.Value),
                Details=element.Attribute("name")==null && element.Attribute("article")==null?null:
                    new ProductDetails((string)element.Attribute("name") ?? "",(string)element.Attribute("article") ?? "",(bool?)element.Attribute("manual") ?? false) };
        }
    }

    sealed class Inventory {
        const string Filename="Остатки.xlsx";
        readonly string path;
        Dictionary<string,ProductDetails> items;
        DateTime modified;
        long length;

        public Inventory(string folder) { path=Path.Combine(folder,Filename); }
        public Dictionary<string,ProductDetails> Load(bool force) {
            var file=new FileInfo(path);
            if(!file.Exists)throw new FileNotFoundException("В папке base отсутствует "+Filename+".",path);
            if(!force && items!=null && modified==file.LastWriteTimeUtc && length==file.Length)return items;
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)) {
                var result=ReadWorkbook(zip);
                modified=file.LastWriteTimeUtc;length=file.Length;items=result;
                return items;
            }
        }
        static XmlReader Reader(ZipArchiveEntry entry) {
            return XmlReader.Create(entry.Open(),new XmlReaderSettings { CloseInput=true,DtdProcessing=DtdProcessing.Prohibit,
                XmlResolver=null,MaxCharactersInDocument=128L*1024*1024 });
        }
        static XElement Root(ZipArchiveEntry entry) {
            if(entry==null)throw new InvalidDataException("В файле Остатки.xlsx отсутствует часть книги Excel.");
            using(var reader=Reader(entry))return XElement.Load(reader);
        }
        static string StringValue(XElement item) {
            if(item==null)return "";
            var ns=item.Name.Namespace;
            return String.Concat(item.Elements().Select(e=>e.Name==ns+"t"?e.Value:(string)e.Element(ns+"t") ?? ""));
        }
        static string[] NumberFormats(ZipArchiveEntry entry) {
            if(entry==null)return new string[0];
            var root=Root(entry);var ns=root.Name.Namespace;
            var custom=root.Descendants(ns+"numFmt").ToDictionary(e=>(int)e.Attribute("numFmtId"),e=>(string)e.Attribute("formatCode"));
            var xfs=root.Element(ns+"cellXfs");
            if(xfs==null)return new string[0];
            return xfs.Elements(ns+"xf").Select(e=>{
                int id=(int?)e.Attribute("numFmtId") ?? 0;
                string format;
                if(!custom.TryGetValue(id,out format))format=id==1?"0":id==2?"0.00":null;
                return format!=null && Regex.IsMatch(format,@"^0+(\.0+)?$")?format:null;
            }).ToArray();
        }
        static string CellValue(XElement cell,string[] strings,string[] formats) {
            var ns=cell.Name.Namespace;
            string type=(string)cell.Attribute("t");
            if(type=="inlineStr")return StringValue(cell.Element(ns+"is"));
            string value=(string)cell.Element(ns+"v") ?? "";
            if(type=="s") {
                int index;
                if(!Int32.TryParse(value,out index) || index<0 || index>=strings.Length)throw new InvalidDataException("Повреждён текст ячейки в Остатки.xlsx.");
                return strings[index];
            }
            if(type=="e")return "";
            int style=(int?)cell.Attribute("s") ?? 0;
            decimal number;
            if((type==null || type=="n") && style>=0 && style<formats.Length && formats[style]!=null &&
                Decimal.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out number))
                return number.ToString(formats[style],CultureInfo.GetCultureInfo("ru-RU"));
            return value;
        }
        static Dictionary<string,ProductDetails> ReadWorkbook(ZipArchive zip) {
            var workbook=Root(zip.GetEntry("xl/workbook.xml"));
            var relations=Root(zip.GetEntry("xl/_rels/workbook.xml.rels")).Elements().ToList();
            var firstSheet=workbook.Descendants(workbook.Name.Namespace+"sheet").FirstOrDefault();
            string id=firstSheet==null?null:(string)firstSheet.Attributes().FirstOrDefault(a=>a.Name.LocalName=="id");
            var sheet=relations.FirstOrDefault(e=>(string)e.Attribute("Id")==id && ((string)e.Attribute("Type") ?? "").EndsWith("/worksheet"));
            if(sheet==null)throw new InvalidDataException("В Остатки.xlsx отсутствует первый лист с товарами.");
            var uri=new Uri(new Uri("http://workbook/xl/workbook.xml"),(string)sheet.Attribute("Target"));
            var entry=zip.GetEntry(Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')));
            if(entry==null)throw new InvalidDataException("Не удалось прочитать лист из Остатки.xlsx.");
            var shared=zip.GetEntry("xl/sharedStrings.xml");
            var strings=shared==null?new string[0]:Root(shared).Elements().Where(e=>e.Name.LocalName=="si").Select(StringValue).ToArray();
            var formats=NumberFormats(zip.GetEntry("xl/styles.xml"));
            var result=new Dictionary<string,ProductDetails>(StringComparer.OrdinalIgnoreCase);
            using(var reader=Reader(entry)) {
                while(reader.Read()) {
                    if(reader.NodeType!=XmlNodeType.Element || reader.LocalName!="row")continue;
                    XElement row;
                    using(var part=reader.ReadSubtree())row=XElement.Load(part);
                    string code=null,name="",article="";
                    int column=0;
                    foreach(var cell in row.Elements(row.Name.Namespace+"c")) {
                        string address=(string)cell.Attribute("r");
                        if(address!=null) {
                            if(address.Length<2 || !Char.IsDigit(address[1]))continue;
                            column=address[0]-'A';
                        }
                        if(column==0)ProductCode.TryNormalize(CellValue(cell,strings,formats),out code);
                        if(column==1)name=CellValue(cell,strings,formats).Trim();
                        if(column==2)article=CellValue(cell,strings,formats).Trim();
                        column++;
                    }
                    if(code!=null && !result.ContainsKey(code))result.Add(code,new ProductDetails(name,article));
                }
            }
            return result;
        }
    }
}
