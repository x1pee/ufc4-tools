using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Ufc4Hud {
public class GlyphEntry { public long offset; public int width; public int height; public string button_id; public string path; public string glyph_kind; public string[] input_ids; public string group; public string direction; public string gesture_style; }
public class GlyphManifest { public GlyphEntry[] supported_same_size_raw_members; }
public static class GlyphRaster {
    static string Short(string key) {
        switch(key){case"LShift":return"LSh";case"RShift":return"RSh";case"LCtrl":return"LCt";case"RCtrl":return"RCt";case"LAlt":return"LAlt";case"RAlt":return"RAlt";case"Backspace":return"BS";case"Space":return"SPC";case"Enter":return"Ent";case"Num Enter":return"NEnt";}
        if(key.StartsWith("Num "))return"N"+key.Substring(4);return key;
    }
    public static void Generate(BindingStore bindings,string manifestPath,string output) {
        var manifest=new JavaScriptSerializer().Deserialize<GlyphManifest>(File.ReadAllText(manifestPath,Encoding.UTF8));
        Directory.CreateDirectory(output);
        foreach(var item in manifest.supported_same_size_raw_members){
            if(item.width<8||item.height<8||item.width>512||item.height>512)throw new Exception("Unexpected glyph dimensions");
            string label=String.IsNullOrEmpty(item.button_id)?"":Short(bindings.DisplayKey(bindings.Primary(item.button_id)));
            using(var bitmap=new Bitmap(item.width,item.height,System.Drawing.Imaging.PixelFormat.Format32bppArgb)){
                using(var g=Graphics.FromImage(bitmap)){
                    g.Clear(Color.Transparent);g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    if(!String.IsNullOrEmpty(item.glyph_kind)&&item.glyph_kind!="key") DrawGroup(g,item,bindings);
                    else {
                    float inset=Math.Max(1,item.width*.065f);var r=new RectangleF(inset,inset,item.width-inset*2-1,item.height-inset*2-1);
                    using(var shape=KeyboardCanvas.Round(r,Math.Max(2,item.width*.12f))){using(var white=new SolidBrush(Color.White))g.FillPath(white,shape);using(var outline=new Pen(Color.FromArgb(65,70,80),Math.Max(1,item.width*.055f)))g.DrawPath(outline,shape);}
                    bool held=item.path.IndexOf("hold",StringComparison.OrdinalIgnoreCase)>=0;
                    float size=item.height*.53f;
                    Font font=null;
                    while(size>5){if(font!=null)font.Dispose();font=new Font("Segoe UI",size,FontStyle.Bold,GraphicsUnit.Pixel);if(g.MeasureString(label,font).Width<=item.width*.77f)break;size-=1;}
                    using(font)using(var ink=new SolidBrush(Color.FromArgb(45,50,60)))g.DrawString(label,font,ink,new RectangleF(1,held?-1:0,item.width-2,item.height-(held?4:0)),new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap});
                    if(held)using(var pen=new Pen(Color.FromArgb(65,70,80),Math.Max(1,item.width*.04f)))g.DrawLine(pen,item.width*.25f,item.height*.83f,item.width*.75f,item.height*.83f);
                    }
                }
                var rgba=new byte[item.width*item.height*4];int k=0;
                for(int y=0;y<item.height;y++)for(int x=0;x<item.width;x++){Color p=bitmap.GetPixel(x,y);rgba[k++]=p.R;rgba[k++]=p.G;rgba[k++]=p.B;rgba[k++]=p.A;}
                File.WriteAllBytes(Path.Combine(output,item.offset.ToString("x")+".rgba"),rgba);
                if(!String.IsNullOrEmpty(item.glyph_kind))bitmap.Save(Path.Combine(output,item.offset.ToString("x")+".png"),System.Drawing.Imaging.ImageFormat.Png);
                if(item.path.EndsWith("/ps/left_trigger.gnf",StringComparison.OrdinalIgnoreCase))bitmap.Save(Path.Combine(output,"preview-L2-key.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
    static void Tile(Graphics g,RectangleF r,string value){
        using(var shape=KeyboardCanvas.Round(r,Math.Max(1.5f,r.Width*.13f))){using(var white=new SolidBrush(Color.White))g.FillPath(white,shape);using(var pen=new Pen(Color.FromArgb(55,62,70),Math.Max(.7f,r.Width*.045f)))g.DrawPath(pen,shape);}
        float size=Math.Max(5,r.Height*.7f);Font font=null;
        while(size>=4){if(font!=null)font.Dispose();font=new Font("Segoe UI",size,FontStyle.Bold,GraphicsUnit.Pixel);if(g.MeasureString(value,font).Width<=r.Width*.88f)break;size-=.5f;}
        using(font)using(var ink=new SolidBrush(Color.FromArgb(35,42,50)))g.DrawString(value,font,ink,r,new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap});
    }
    static string Label(BindingStore bindings,string id){return Short(bindings.DisplayKey(bindings.Primary(id)));}
    static void Arrow(Graphics g,float x1,float y1,float x2,float y2,float width){using(var pen=new Pen(Color.FromArgb(45,54,63),width)){pen.CustomEndCap=new AdjustableArrowCap(2.2f,2.8f);g.DrawLine(pen,x1,y1,x2,y2);}}
    static void DrawGroup(Graphics g,GlyphEntry item,BindingStore bindings){
        string[] ids=item.input_ids??new string[0];float w=item.width,h=item.height;
        if(ids.Length==0)throw new Exception("Missing grouped glyph inputs: "+item.path);
        if(item.glyph_kind=="sequence"){
            float th=Math.Min(h*.29f,(h-6-(ids.Length-1)*7)/ids.Length);float tw=w*.73f;float y=2;
            for(int i=0;i<ids.Length;i++){Tile(g,new RectangleF((w-tw)/2,y,tw,th),Label(bindings,ids[i]));y+=th;if(i<ids.Length-1){Arrow(g,w/2,y+1,w/2,y+6,.85f);y+=7;}}
            return;
        }
        bool horizontal=ids.Length==2&&item.direction=="horizontal";
        bool vertical=ids.Length==2&&item.direction=="vertical";
        if(horizontal){float gap=w*.12f;float tw=(w-gap-4)/2;Tile(g,new RectangleF(1,h*.26f,tw,h*.40f),Label(bindings,ids[0]));Tile(g,new RectangleF(w-tw-1,h*.26f,tw,h*.40f),Label(bindings,ids[1]));using(var f=new Font("Segoe UI",h*.24f,FontStyle.Bold,GraphicsUnit.Pixel))using(var b=new SolidBrush(Color.FromArgb(45,54,63)))g.DrawString("/",f,b,new RectangleF(w/2-gap/2,h*.30f,gap,h*.36f),new StringFormat{Alignment=StringAlignment.Center});return;}
        if(vertical){float tw=w*.7f,th=h*.32f;Tile(g,new RectangleF((w-tw)/2,1,tw,th),Label(bindings,ids[0]));Tile(g,new RectangleF((w-tw)/2,h-th-1,tw,th),Label(bindings,ids[1]));using(var f=new Font("Segoe UI",h*.22f,FontStyle.Bold,GraphicsUnit.Pixel))using(var b=new SolidBrush(Color.FromArgb(45,54,63)))g.DrawString("/",f,b,new RectangleF(w*.35f,h*.37f,w*.3f,h*.23f),new StringFormat{Alignment=StringAlignment.Center});return;}
        float cw=w*.31f,ch=Math.Min(h*.31f,cw*1.15f),cy=h*.51f;
        foreach(string id in ids){float x=(w-cw)/2,y=cy-ch/2;
            if(id.EndsWith("_up")||id=="up")y=cy-ch*1.6f;
            else if(id.EndsWith("_down")||id=="down")y=cy+ch*.6f;
            else if(id.EndsWith("_left")||id=="left")x=1;
            else if(id.EndsWith("_right")||id=="right")x=w-cw-1;
            Tile(g,new RectangleF(x,Math.Max(1,Math.Min(h-ch-1,y)),cw,ch),Label(bindings,id));
        }
        if(item.glyph_kind=="gesture_group"){
            using(var pen=new Pen(Color.FromArgb(40,49,58),Math.Max(.8f,w*.022f))){pen.CustomEndCap=new AdjustableArrowCap(2,2.6f);if(item.gesture_style=="upper_arcs"){g.DrawArc(pen,1,1,w-3,h-3,180,80);g.DrawArc(pen,1,1,w-3,h-3,0,-80);}else{for(int start=0;start<360;start+=90)g.DrawArc(pen,1,1,w-3,h-3,start,-75);}}
        }
    }
}
}
