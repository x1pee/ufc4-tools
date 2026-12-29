using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Ufc4Hud {
public static class CaptionModes {
    public const string OutsideFight="outside_fight", Always="always";
    public static bool Valid(string mode){return mode==OutsideFight||mode==Always;}
    public static string Label(string mode){return mode==Always?"Всегда":"Вне боя";}
}

public sealed class CaptionPresentation {
    public int XPercent=50,BottomPercent=6,OutsideText=100,OutsideBackground=70,InText=60,InBackground=30;
    public static readonly string[] Fields={"position.x_percent","position.bottom_percent","outside_fight.text_opacity","outside_fight.background_opacity","in_fight.text_opacity","in_fight.background_opacity"};
    public int Get(string field){switch(field){case "position.x_percent":return XPercent;case "position.bottom_percent":return BottomPercent;case "outside_fight.text_opacity":return OutsideText;case "outside_fight.background_opacity":return OutsideBackground;case "in_fight.text_opacity":return InText;case "in_fight.background_opacity":return InBackground;default:throw new ArgumentException("Неизвестная настройка оформления.");}}
    public void Set(string field,int value){if(value<0||value>100)throw new ArgumentOutOfRangeException("value");switch(field){case "position.x_percent":XPercent=value;break;case "position.bottom_percent":BottomPercent=value;break;case "outside_fight.text_opacity":OutsideText=value;break;case "outside_fight.background_opacity":OutsideBackground=value;break;case "in_fight.text_opacity":InText=value;break;case "in_fight.background_opacity":InBackground=value;break;default:throw new ArgumentException("Неизвестная настройка оформления.");}}
    public static int Percent(object value,int fallback){
        if(!(value is byte||value is sbyte||value is short||value is ushort||value is int||value is uint||value is long||value is ulong||value is float||value is double||value is decimal))return fallback;
        try{double number=Convert.ToDouble(value,CultureInfo.InvariantCulture);if(Double.IsNaN(number)||Double.IsInfinity(number))return fallback;return (int)Math.Max(0,Math.Min(100,number));}catch{return fallback;}
    }
}

// Only this mutable sidecar is written. Every save patches a fresh document.
public sealed class CaptionVisibilityStore {
    public readonly string PathName;
    const int Limit=8192;
    readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=Limit,RecursionLimit=16};
    public CaptionVisibilityStore(string path){PathName=Path.GetFullPath(path);}
    byte[] ReadBytes(){
        using(var f=new FileStream(PathName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
            if(f.Length>Limit)throw new InvalidDataException("Настройка слишком большая.");
            var bytes=new byte[(int)f.Length];int n=0,r;while(n<bytes.Length&&(r=f.Read(bytes,n,bytes.Length-n))>0)n+=r;
            if(n!=bytes.Length||f.ReadByte()!=-1)throw new IOException("Настройка изменилась.");return bytes;
        }
    }
    Dictionary<string,object> Parse(byte[] bytes){
        var data=json.DeserializeObject(new UTF8Encoding(false,true).GetString(bytes))as Dictionary<string,object>;object version;
        if(data==null||!data.TryGetValue("schema_version",out version)||!(version is int)||(int)version!=1)throw new InvalidDataException("Версия настройки не поддерживается.");
        return data;
    }
    Dictionary<string,object> Current(){return File.Exists(PathName)?Parse(ReadBytes()):new Dictionary<string,object>{{"schema_version",1},{"mode",CaptionModes.OutsideFight}};}
    public string LoadOnOpen(){var data=Current();object mode;return data.TryGetValue("mode",out mode)&&mode is string&&CaptionModes.Valid((string)mode)?(string)mode:CaptionModes.OutsideFight;}
    static Dictionary<string,object> PresentationObject(Dictionary<string,object> data,bool create){
        object value;
        if(!data.TryGetValue("presentation",out value)){
            if(!create)return null;
            var result=new Dictionary<string,object>{{"schema_version",1}};data["presentation"]=result;
            var defaults=new CaptionPresentation();foreach(string field in CaptionPresentation.Fields)Put(result,field,defaults.Get(field));return result;
        }
        var presentation=value as Dictionary<string,object>;object version;
        if(presentation==null||!presentation.TryGetValue("schema_version",out version)||!(version is int)||(int)version!=1)throw new InvalidDataException("Версия оформления не поддерживается.");
        return presentation;
    }
    static object Value(Dictionary<string,object> root,string field){
        string[] parts=field.Split('.');object group,value;
        if(!root.TryGetValue(parts[0],out group))return null;var dictionary=group as Dictionary<string,object>;
        return dictionary!=null&&dictionary.TryGetValue(parts[1],out value)?value:null;
    }
    static void Put(Dictionary<string,object> root,string field,int value){
        string[] parts=field.Split('.');object item;Dictionary<string,object> group=null;
        if(root.TryGetValue(parts[0],out item))group=item as Dictionary<string,object>;
        if(group==null){group=new Dictionary<string,object>();root[parts[0]]=group;}group[parts[1]]=value;
    }
    public CaptionPresentation LoadPresentation(){
        var result=new CaptionPresentation();var presentation=PresentationObject(Current(),false);if(presentation==null)return result;
        foreach(string field in CaptionPresentation.Fields)result.Set(field,CaptionPresentation.Percent(Value(presentation,field),result.Get(field)));return result;
    }
    static bool Equal(byte[] a,byte[] b){if(a==null||b==null)return a==b;if(a.Length!=b.Length)return false;for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;return true;}
    void SavePatch(Action<Dictionary<string,object>> patch){
        string mutexName;using(var sha=SHA256.Create())mutexName="Local\\UFC4CaptionVisibility_"+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(PathName.ToUpperInvariant()))).Replace("-","");
        using(var mutex=new Mutex(false,mutexName)){
            bool entered=false;string temporary=null;
            try{
                try{entered=mutex.WaitOne(250);}catch(AbandonedMutexException){entered=true;}if(!entered)throw new IOException("Настройка уже сохраняется.");
                byte[] before=File.Exists(PathName)?ReadBytes():null;var data=before==null?new Dictionary<string,object>{{"schema_version",1},{"mode",CaptionModes.OutsideFight}}:Parse(before);
                patch(data);byte[] payload=new UTF8Encoding(false).GetBytes(json.Serialize(data));if(payload.Length>Limit)throw new InvalidDataException("Настройка слишком большая.");
                Directory.CreateDirectory(Path.GetDirectoryName(PathName));temporary=PathName+".owned-"+Guid.NewGuid().ToString("N")+".tmp";
                using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.Read,4096,FileOptions.WriteThrough)){output.Write(payload,0,payload.Length);output.Flush(true);}
                if(before==null)File.Move(temporary,PathName);
                else{if(!File.Exists(PathName)||!Equal(before,ReadBytes()))throw new IOException("Настройка изменилась. Открой меню снова.");File.Replace(temporary,PathName,null,true);}
                temporary=null;
            }finally{if(temporary!=null&&File.Exists(temporary))File.Delete(temporary);if(entered)mutex.ReleaseMutex();}
        }
    }
    public void SaveMode(string mode){if(!CaptionModes.Valid(mode))throw new ArgumentException("Неизвестный режим.");SavePatch(delegate(Dictionary<string,object> data){data["mode"]=mode;});}
    public void SavePresentationFields(IDictionary<string,int> fields){
        if(fields==null)throw new ArgumentNullException("fields");var copy=new Dictionary<string,int>();var defaults=new CaptionPresentation();
        foreach(var field in fields){defaults.Set(field.Key,field.Value);copy[field.Key]=field.Value;}
        if(copy.Count==0)return;
        SavePatch(delegate(Dictionary<string,object> data){var presentation=PresentationObject(data,true);foreach(var field in copy)Put(presentation,field.Key,field.Value);});
    }
    public void ResetPresentation(){var defaults=new CaptionPresentation();var fields=new Dictionary<string,int>();foreach(string field in CaptionPresentation.Fields)fields[field]=defaults.Get(field);SavePresentationFields(fields);}
}


public enum CaptionKeyAction { None, Toggle, Hide }
public sealed class CaptionMenuCycle {
    bool open;
    public bool Apply(CaptionKeyAction action){if(action==CaptionKeyAction.Hide)open=false;else if(action==CaptionKeyAction.Toggle)open=!open;return open;}
}
// Pure state machine. Every key still passes to native SDL; repeats do not toggle.
public sealed class CaptionInsertState {
    bool insert;
    public void Reset(){insert=false;}
    public CaptionKeyAction Key(int key,bool down,bool gameForeground){
        bool wasInsert=insert;
        if(key==0x2d)insert=down;
        if(!down||!gameForeground)return CaptionKeyAction.None;
        if(key==0x2d&&!wasInsert)return CaptionKeyAction.Toggle;
        if(key==0x1b)return CaptionKeyAction.Hide;
        return CaptionKeyAction.None;
    }
}

public static class CaptionCompanionLayout {
    public static Point Position(Rectangle game,float scale,float menuX,float menuY,Size panel){
        int left=game.Left+(menuX>=0?(int)(game.Width*menuX):(int)(40*scale));
        int top=game.Top+(menuY>=0?(int)(game.Height*menuY):(int)(40*scale));
        int x=left+(int)(632*scale),y=top;
        return new Point(Math.Max(game.Left,Math.Min(x,game.Right-panel.Width)),Math.Max(game.Top,Math.Min(y,game.Bottom-panel.Height)));
    }
}

// Normal click semantics are retained. Top-level NOACTIVATE handles activation.
sealed class NonFocusRadio : RadioButton { public NonFocusRadio(){TabStop=false;} }
sealed class NonFocusButton : Button { public NonFocusButton(){TabStop=false;} }
sealed class CaptionPresentationPreview : Control {
    int textOpacity=60,backgroundOpacity=30;
    readonly Font english=new Font("Segoe UI",9.5f,FontStyle.Bold),russian=new Font("Segoe UI",9);
    public CaptionPresentationPreview(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);}
    public void SetOpacity(int text,int background){textOpacity=text;backgroundOpacity=background;Invalidate();}
    protected override void OnPaint(PaintEventArgs e){
        var rect=ClientRectangle;using(var backdrop=new System.Drawing.Drawing2D.LinearGradientBrush(rect,Color.FromArgb(46,58,65),Color.FromArgb(15,22,28),25))e.Graphics.FillRectangle(backdrop,rect);
        int ink=(int)Math.Round(textOpacity*255.0/100),plate=(int)Math.Round(backgroundOpacity*255.0/100);
        using(var black=new SolidBrush(Color.FromArgb(plate,0,0,0)))e.Graphics.FillRectangle(black,8,9,Width-16,Height-18);
        using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})using(var brush=new SolidBrush(Color.FromArgb(ink,255,255,255)))using(var shadow=new SolidBrush(Color.FromArgb(ink,0,0,0))){
            var en=new RectangleF(8,12,Width-16,23);var ru=new RectangleF(8,34,Width-16,22);var enShadow=en;enShadow.Offset(1,1);var ruShadow=ru;ruShadow.Offset(1,1);
            e.Graphics.DrawString("What a left hand!",english,shadow,enShadow,format);e.Graphics.DrawString("Какой левый удар!",russian,shadow,ruShadow,format);e.Graphics.DrawString("What a left hand!",english,brush,en,format);e.Graphics.DrawString("Какой левый удар!",russian,brush,ru,format);
        }
    }
    protected override void Dispose(bool disposing){if(disposing){english.Dispose();russian.Dispose();}base.Dispose(disposing);}
}

sealed class CaptionModePanel : Form {
    [DllImport("user32.dll",SetLastError=true)]static extern bool SetWindowDisplayAffinity(IntPtr window,uint affinity);
    readonly CaptionVisibilityStore store;readonly RadioButton outside,always;readonly Label note,xLabel,heightLabel,textLabel,backgroundLabel;
    readonly TrackBar xSlider,heightSlider,textSlider,backgroundSlider;readonly Button inTab,outTab;
    readonly CaptionPresentationPreview preview;
    readonly System.Windows.Forms.Timer saveTimer;readonly Dictionary<string,int> pending=new Dictionary<string,int>();
    CaptionPresentation presentation=new CaptionPresentation();string saved=CaptionModes.OutsideFight,editing="in_fight";bool loading,presentationSupported=true;
    public bool CaptureExcluded {get;private set;}public int CaptureAffinityError {get;private set;}
    readonly Color muted=Color.FromArgb(170,170,170),gold=Color.FromArgb(235,232,78);
    public CaptionModePanel(CaptionVisibilityStore settings){
        store=settings;Text="Субтитры";ClientSize=new Size(340,430);FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;StartPosition=FormStartPosition.Manual;AutoScaleMode=AutoScaleMode.Dpi;
        BackColor=Color.FromArgb(18,18,18);ForeColor=Color.White;Font=new Font("Segoe UI",9.5f);
        Controls.Add(new Label{Text="Субтитры",Location=new Point(12,7),Size=new Size(280,25),Font=new Font("Segoe UI",11,FontStyle.Bold)});
        var close=Button("×",306,5,27,27);close.Name="close";close.Click+=delegate{Hide();};Controls.Add(close);
        Controls.Add(new Label{Text="Показывать",Location=new Point(14,44),Size=new Size(93,23),ForeColor=muted});
        outside=new NonFocusRadio{Name="mode-outside",Text="Вне боя",Location=new Point(108,38),Size=new Size(110,29),ForeColor=Color.White};always=new NonFocusRadio{Name="mode-always",Text="Всегда",Location=new Point(228,38),Size=new Size(100,29),ForeColor=Color.White};
        outside.Click+=delegate{SaveMode(CaptionModes.OutsideFight);};always.Click+=delegate{SaveMode(CaptionModes.Always);};Controls.Add(outside);Controls.Add(always);
        Controls.Add(new Label{Text="ПОЛОЖЕНИЕ",Location=new Point(12,73),Size=new Size(316,18),ForeColor=muted,Font=new Font("Segoe UI",8,FontStyle.Bold)});
        xLabel=LabelAt(94);xSlider=Slider("position-x",113,delegate(int value){Queue("position.x_percent",value);});
        heightLabel=LabelAt(137);heightSlider=Slider("position-height",156,delegate(int value){Queue("position.bottom_percent",value);});
        inTab=Button("В бою",12,188,151,27);inTab.Name="profile-in";outTab=Button("Вне боя",177,188,151,27);outTab.Name="profile-out";
        inTab.Click+=delegate{SelectProfile("in_fight");};outTab.Click+=delegate{SelectProfile("outside_fight");};Controls.Add(inTab);Controls.Add(outTab);
        textLabel=LabelAt(225);textSlider=Slider("text-opacity",244,delegate(int value){Queue(editing+".text_opacity",value);});
        backgroundLabel=LabelAt(268);backgroundSlider=Slider("background-opacity",287,delegate(int value){Queue(editing+".background_opacity",value);});
        preview=new CaptionPresentationPreview{Name="presentation-preview",Location=new Point(12,315),Size=new Size(316,62)};Controls.Add(preview);
        var reset=Button("Сбросить оформление",12,384,316,26);reset.Name="reset-presentation";reset.Click+=delegate{ResetPresentation();};Controls.Add(reset);
        note=new Label{Text="Изменения сохраняются автоматически.",Location=new Point(12,413),Size=new Size(316,17),Font=new Font("Segoe UI",7.5f),ForeColor=muted};Controls.Add(note);
        saveTimer=new System.Windows.Forms.Timer();saveTimer.Interval=250;saveTimer.Tick+=delegate{FlushPresentation();};UpdatePresentationControls();
    }
    Button Button(string text,int x,int y,int width,int height){var b=new NonFocusButton{Text=text,Location=new Point(x,y),Size=new Size(width,height),FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(32,32,32),ForeColor=Color.White,TabStop=false};b.FlatAppearance.BorderSize=0;return b;}
    Label LabelAt(int y){var label=new Label{Location=new Point(12,y),Size=new Size(316,20)};Controls.Add(label);return label;}
    TrackBar Slider(string name,int y,Action<int> changed){var bar=new TrackBar{Name=name,Location=new Point(8,y),Size=new Size(324,24),AutoSize=false,Minimum=0,Maximum=100,TickStyle=TickStyle.None,SmallChange=1,LargeChange=5,TabStop=false};bar.ValueChanged+=delegate{if(!loading)changed(bar.Value);};Controls.Add(bar);return bar;}
    void SelectSaved(){outside.Checked=saved==CaptionModes.OutsideFight;always.Checked=saved==CaptionModes.Always;}
    void Message(string text,bool error){note.Text=text;note.ForeColor=error?Color.Salmon:muted;}
    void UpdatePresentationControls(){
        loading=true;
        try{xSlider.Value=presentation.XPercent;heightSlider.Value=presentation.BottomPercent;textSlider.Value=presentation.Get(editing+".text_opacity");backgroundSlider.Value=presentation.Get(editing+".background_opacity");
            xLabel.Text="По горизонтали "+xSlider.Value+"%";heightLabel.Text="Высота "+heightSlider.Value+"%";textLabel.Text="Текст "+textSlider.Value+"%";backgroundLabel.Text="Подложка "+backgroundSlider.Value+"%";
            inTab.BackColor=editing=="in_fight"?gold:Color.FromArgb(32,32,32);inTab.ForeColor=editing=="in_fight"?Color.Black:Color.White;outTab.BackColor=editing=="outside_fight"?gold:Color.FromArgb(32,32,32);outTab.ForeColor=editing=="outside_fight"?Color.Black:Color.White;
            preview.SetOpacity(textSlider.Value,backgroundSlider.Value);
            foreach(var slider in new[]{xSlider,heightSlider,textSlider,backgroundSlider})slider.Enabled=presentationSupported;
        }finally{loading=false;}
    }
    void Queue(string field,int value){presentation.Set(field,value);pending[field]=value;UpdatePresentationControls();Message("Изменения сохраняются автоматически.",false);saveTimer.Stop();saveTimer.Start();}
    void FlushPresentation(){
        saveTimer.Stop();if(pending.Count==0)return;
        try{store.SavePresentationFields(pending);pending.Clear();Message("Сохранено.",false);}catch{Message("Не удалось сохранить оформление.",true);}
    }
    void SelectProfile(string profile){FlushPresentation();editing=profile;try{var fresh=store.LoadPresentation();foreach(var field in pending)fresh.Set(field.Key,field.Value);presentation=fresh;presentationSupported=true;}catch{presentationSupported=false;Message("Версия оформления не поддерживается.",true);}UpdatePresentationControls();}
    void SaveMode(string mode){try{store.SaveMode(mode);saved=mode;Message("Сохранено.",false);}catch{Message("Не удалось сохранить режим.",true);}SelectSaved();}
    void ResetPresentation(){try{store.ResetPresentation();saveTimer.Stop();pending.Clear();presentation=store.LoadPresentation();presentationSupported=true;UpdatePresentationControls();Message("Оформление сброшено.",false);}catch{Message("Не удалось сбросить оформление.",true);}}
    public void OpenAt(Point point){
        try{saved=store.LoadOnOpen();}catch{saved=CaptionModes.OutsideFight;Message("Не удалось прочитать настройку.",true);}SelectSaved();
        try{presentation=store.LoadPresentation();foreach(var field in pending)presentation.Set(field.Key,field.Value);presentationSupported=true;}catch{presentationSupported=false;Message("Версия оформления не поддерживается.",true);}UpdatePresentationControls();Location=point;Show();
    }
    protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);if(!Visible&&saveTimer!=null)FlushPresentation();}
    protected override void Dispose(bool disposing){if(disposing&&saveTimer!=null){FlushPresentation();saveTimer.Dispose();}base.Dispose(disposing);}
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);try{CaptureExcluded=SetWindowDisplayAffinity(Handle,0x11);CaptureAffinityError=CaptureExcluded?0:Marshal.GetLastWin32Error();}catch{CaptureExcluded=false;CaptureAffinityError=-1;}}
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x80|0x8;return p;}}
    protected override void WndProc(ref Message message){if(message.Msg==0x21){message.Result=new IntPtr(3);return;}base.WndProc(ref message);}
}


// Event-driven input only. No settings I/O, process scan or UI work in hook.
public sealed class CaptionInsertCompanion : IDisposable {
    delegate IntPtr HookProc(int code,IntPtr w,IntPtr l);
    [StructLayout(LayoutKind.Sequential)]struct KeyboardData{public uint key,scan,flags,time;public UIntPtr extra;}
    [StructLayout(LayoutKind.Sequential)]struct NativeRect{public int left,top,right,bottom;}
    [DllImport("user32.dll",SetLastError=true)]static extern IntPtr SetWindowsHookEx(int type,HookProc hook,IntPtr module,uint thread);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr w,IntPtr l);
    [DllImport("kernel32.dll")]static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll")]static extern bool GetClientRect(IntPtr window,out NativeRect rect);
    [DllImport("user32.dll")]static extern bool ClientToScreen(IntPtr window,ref Point point);
    [DllImport("user32.dll")]static extern uint GetDpiForWindow(IntPtr window);
    readonly Form owner;readonly string ini;readonly CaptionVisibilityStore store;readonly CaptionInsertState state=new CaptionInsertState();
    readonly HookProc callback;readonly CaptionMenuCycle cycle=new CaptionMenuCycle();HashSet<int> gamePids=new HashSet<int>();CaptionModePanel panel;IntPtr hook,gameWindow;bool disposed;
    public int LastHookError {get;private set;}
    public CaptionInsertCompanion(Form dispatcher,string settingsPath,string configPath){owner=dispatcher;store=new CaptionVisibilityStore(settingsPath);ini=configPath;callback=OnKey;}
    bool GameForeground(){uint pid;GetWindowThreadProcessId(GetForegroundWindow(),out pid);return gamePids.Contains((int)pid);}
    public void UpdateContext(int[] ids,IntPtr foreground,bool isGameForeground){
        if(disposed)return;gamePids=new HashSet<int>(ids);
        if(ids.Length>0&&hook==IntPtr.Zero){hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);if(hook==IntPtr.Zero)LastHookError=Marshal.GetLastWin32Error();}
        if(isGameForeground)gameWindow=foreground;
        else{if(panel!=null)panel.Hide();}
        if(ids.Length==0){state.Reset();cycle.Apply(CaptionKeyAction.Hide);if(hook!=IntPtr.Zero){UnhookWindowsHookEx(hook);hook=IntPtr.Zero;}}
    }
    IntPtr OnKey(int code,IntPtr w,IntPtr l){
        try{
            int kind=w.ToInt32();bool down=kind==0x100||kind==0x104,up=kind==0x101||kind==0x105;
            if(code>=0&&(down||up)){
                var data=(KeyboardData)Marshal.PtrToStructure(l,typeof(KeyboardData));
                var action=state.Key((int)data.key,down,GameForeground());
                if(action!=CaptionKeyAction.None&&owner.IsHandleCreated&&!owner.IsDisposed)
                    owner.BeginInvoke((Action)delegate{Dispatch(action);});
            }
        }catch{} // Input must always continue, including disposal races.
        return CallNextHookEx(hook,code,w,l);
    }
    void Dispatch(CaptionKeyAction action){
        if(disposed)return;
        bool show=cycle.Apply(action);
        if(!show||!GameForeground()){if(panel!=null)panel.Hide();return;}
        if(panel==null)panel=new CaptionModePanel(store);
        NativeRect rect;Point origin=Point.Empty;
        if(gameWindow==IntPtr.Zero||!GetClientRect(gameWindow,out rect)||!ClientToScreen(gameWindow,ref origin))return;
        var game=new Rectangle(origin.X,origin.Y,Math.Max(1,rect.right-rect.left),Math.Max(1,rect.bottom-rect.top));
        float scale=1;try{scale=Math.Max(1,GetDpiForWindow(gameWindow)/96f);}catch{}
        float menuX=-1,menuY=-1;
        try{if(new FileInfo(ini).Length<65536)foreach(string line in File.ReadAllLines(ini)){
            int equals=line.IndexOf('=');if(equals<0||line.Substring(0,equals).Trim()!="menu_pos")continue;
            string[] values=line.Substring(equals+1).Split(',');float x,y;
            if(values.Length==2&&Single.TryParse(values[0],NumberStyles.Float,CultureInfo.InvariantCulture,out x)&&Single.TryParse(values[1],NumberStyles.Float,CultureInfo.InvariantCulture,out y)&&x>=0&&x<=1&&y>=0&&y<=1){menuX=x;menuY=y;}
        }}catch{}
        panel.OpenAt(CaptionCompanionLayout.Position(game,scale,menuX,menuY,panel.Size));
    }
    public void Dispose(){if(disposed)return;disposed=true;if(hook!=IntPtr.Zero){UnhookWindowsHookEx(hook);hook=IntPtr.Zero;}if(panel!=null)panel.Dispose();}
}
}
