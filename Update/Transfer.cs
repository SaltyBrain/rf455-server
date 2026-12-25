using System.Drawing.Drawing2D;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

// Only bytes read from the archive count. Decompression and verification are separate stages.
internal sealed class Transfer
{
    internal string Path;
    internal int Count, Completed;
    internal long Size, Current, Total, Received;
    internal double Speed;
    private readonly Action<Transfer> publish;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private long lastTime, lastBytes, lastReport;
    internal Transfer(int count, long total, Action<Transfer> publish)
    {
        Count = count; Total = total; this.publish = publish;
    }
    internal void Begin(string name, long size)
    {
        Path = name; Size = size; Current = 0;
        Notify(Completed == 0 || Size >= 262144);
    }
    internal void Add(int bytes)
    {
        Current += bytes; Received += bytes;
        Notify(Current == Size && Size >= 262144);
    }
    internal void Finish()
    {
        Completed++;
        Notify(Completed == Count);
    }
    private void Notify(bool force)
    {
        if (publish == null) return;
        long now = clock.ElapsedMilliseconds;
        if (!force && now - lastReport < 160) return;
        if (now - lastTime >= 500)
        {
            Speed = (Received - lastBytes) * 1000.0 / (now - lastTime);
            lastTime = now; lastBytes = Received;
        }
        lastReport = now;
        publish((Transfer)MemberwiseClone());
    }

    private static readonly string[] Units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    internal static string Format(double bytes)
    {
        int i = 0;
        while (bytes >= 1024 && i < Units.Length - 1) { bytes /= 1024; i++; }
        return bytes.ToString(i == 0 ? "N0" : "#,0.##", Russian) + " " + Units[i];
    }
    internal static string Pair(long done, long total) { return Format(done) + " / " + Format(total); }
}

internal sealed class TransferPanel : Panel
{
    private readonly string folder;
    private readonly bool startup;
    private string stage;
    private Transfer data;
    private int percent;
    private bool failed, idle;
    private readonly Timer timer = new Timer { Interval = 1800 };
    private readonly ToolTip hint = new ToolTip();
    private static Color C(int rgb) { return Color.FromArgb(0xff, (rgb >> 16)&255, (rgb >> 8)&255, rgb&255); }
    private const int Ink = 0xf0f6ff, Muted = 0xa1b2c9, Accent = 0x54dfd1;
    internal TransferPanel(string path, bool start)
    {
        folder = path; startup = start;
        DoubleBuffered = true; ResizeRedraw = true;
        BackColor = C(0x101722);
        Dock = DockStyle.Fill;
        timer.Tick += delegate { timer.Stop(); idle = true; Invalidate(); };
        ResetDisplay();
    }
    internal void ResetDisplay()
    {
        data = null; failed = false;
        Stage("Проверяем файлы…", 0);
    }
    internal void Failure()
    {
        failed = true;
        Stage("Обновление прервано", percent);
    }
    internal void Stage(string text, int progress)
    {
        timer.Stop();
        stage = text; percent = progress;
        hint.SetToolTip(this, folder);
        Invalidate();
    }
    internal void ShowProgress(object sender, ProgressChangedEventArgs e)
    {
        var t = e.UserState as Transfer;
        if (t == null) { Stage((string)e.UserState, e.ProgressPercentage); return; }
        stage = null;
        if (data == null || data.Path != t.Path) hint.SetToolTip(this, t.Path + Environment.NewLine + folder);
        data = t;
        percent = t.Total > 0 ? (int)(100.0 * t.Received / t.Total) : (t.Completed == t.Count ? 100 : 0);
        timer.Stop(); idle = false; timer.Start();
        Invalidate();
    }
    private static GraphicsPath Box(float x,float y,float w,float h,float r)
    {
        var p = new GraphicsPath();
        float d = r*2;
        p.AddArc(x,y,d,d,180,90); p.AddArc(x+w-d,y,d,d,270,90);
        p.AddArc(x+w-d,y+h-d,d,d,0,90); p.AddArc(x,y+h-d,d,d,90,90);
        p.CloseFigure(); return p;
    }
    private static void Fill(Graphics g,int color,int x,int y,int w,int h,int radius)
    {
        using (var shape = Box(x,y,w,h,radius))
        using (var b = new SolidBrush(C(color))) g.FillPath(b,shape);
    }
    private static void Write(Graphics g,string value,int x,int y,int w,int h,int size,int color,bool strong=false,bool right=false,bool center=false)
    {
        using (var f = new Font(strong ? "Segoe UI Semibold" : "Segoe UI",size,GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(C(color)))
        using (var fmt = new StringFormat { LineAlignment = StringAlignment.Center,
            Alignment = center ? StringAlignment.Center : right ? StringAlignment.Far : StringAlignment.Near,
            FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            g.DrawString(value,f,brush,new RectangleF(x,y,w,h),fmt);
    }
    private static void Icon(Graphics g,int i,int x,int y)
    {
        var state = g.Save();
        g.TranslateTransform(x,y);
        using (var pen = new Pen(C(Accent),1.6f))
        {
            pen.LineJoin = LineJoin.Round; pen.StartCap = pen.EndCap = LineCap.Round;
            if (i == 0) {
                g.DrawLines(pen,new Point[]{new Point(3,1),new Point(11,1),new Point(16,6),new Point(16,18),new Point(3,18),new Point(3,1)});
                g.DrawLines(pen,new Point[]{new Point(10,2),new Point(10,7),new Point(15,7)});
                g.DrawLine(pen,6,11,12,11); g.DrawLine(pen,6,14,10,14);
            } else if (i == 1) {
                g.DrawArc(pen,1,3,17,17,152,236); g.DrawLine(pen,9,12,14,7);
                g.DrawLine(pen,6,16,13,16);
            } else if (i == 2) {
                g.DrawLine(pen,9,1,9,12); g.DrawLines(pen,new Point[]{new Point(4,8),new Point(9,13),new Point(14,8)});
                g.DrawLines(pen,new Point[]{new Point(1,13),new Point(1,17),new Point(17,17),new Point(17,13)});
            } else {
                g.DrawPolygon(pen,new Point[]{new Point(1,5),new Point(9,1),new Point(17,5),new Point(9,9)});
                for(int k=9;k<=13;k+=4) g.DrawLines(pen,new Point[]{new Point(1,k),new Point(9,k+4),new Point(17,k)});
            }
        }
        g.Restore(state);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.ScaleTransform(Width/660f,Height/438f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using (var top = new LinearGradientBrush(new Rectangle(0,0,660,82),C(0x192a40),C(0x143138),0f))
            g.FillRectangle(top,0,0,660,82);
        using (var line = new Pen(C(0x20444a),1))
            for(int j=0;j<13;j++)g.DrawLines(line,new Point[]{new Point(350+j*14,81),new Point(455+j*14,0),new Point(554+j*14,81)});
        using (var b = new SolidBrush(C(Accent)))
        {
            g.FillPolygon(b,new Point[]{new Point(25,23),new Point(66,23),new Point(57,32),new Point(41,32),new Point(55,46),new Point(46,57),new Point(46,48)});
            g.FillPolygon(b,new Point[]{new Point(25,35),new Point(38,48),new Point(38,60),new Point(25,47)});
        }
        Write(g,"DRAGONBORN",78,13,230,33,21,Ink,true);
        Write(g,"RF ONLINE   /   4.55",79,43,240,22,12,Muted,true);
        Fill(g,0x10232e,468,24,164,34,17);
        Write(g,startup ? "Запуск сервера" : "Обновление",468,24,164,34,14,Accent,true,false,true);
        int color = failed ? 0xff957a : Accent;
        bool active = stage == null;
        string headline = active ? (data.Completed == data.Count ? "Загрузка завершена" : "Загрузка файлов") : stage;
        Write(g,headline,25,97,535,36,headline.Length>36 ? 17 : 22,Ink,true);
        Write(g,failed ? "" : percent+" %",555,97,80,36,21,color,true,true);
        string sub = active ? data.Path : folder;
        if (active && sub.Length > 68) sub = "…/" + System.IO.Path.GetFileName(sub);
        Write(g,sub,26,134,608,24,14,Muted);
        Fill(g,0x2a394d,28,169,604,9,4);
        if (percent > 0)
        {
            using (var shape = Box(28,169,Math.Max(9,604*percent/100),9,4))
            using (var b = new LinearGradientBrush(new Rectangle(28,169,604,9),C(0x548cff),C(color),0f))
                g.FillPath(b,shape);
        }
        string[] labels = {"Скачано файлов","Скорость загрузки","Текущий файл","Общий объём загрузки"};
        string[] values = {"—","—","—","—"};
        if (data != null)
        {
            values[0] = data.Completed+" / "+data.Count;
            if (active) values[1] = idle ? "0 Б/с" : data.Speed > 0 ? Transfer.Format(data.Speed)+"/с" : "—";
            values[2] = Transfer.Pair(data.Current,data.Size);
            values[3] = Transfer.Pair(data.Received,data.Total);
        }
        else if (percent == 100 && !failed) { values[0]="0 / 0"; values[3]="0 Б"; }
        for(int i=0;i<4;i++)
        {
            int x = 28+i%2*308, y = 201+i/2*85;
            Fill(g,0x1a2535,x,y,296,75,10);
            Icon(g,i,x+15,y+13);
            Write(g,labels[i],x+41,y+8,249,26,14,Muted);
            Write(g,values[i],x+13,y+32,269,34,values[i].Length>23 ? 16 : 20,Ink,true);
        }
        string footer = startup ? "После проверки откроется GoMMO Manager" : "Папка сервера";
        if(active && !idle && data.Speed>0 && data.Total>data.Received)
        {
            var eta = TimeSpan.FromSeconds(Math.Ceiling((data.Total-data.Received)/data.Speed));
            footer = "Осталось примерно " + (eta.TotalHours>=1 ? (int)eta.TotalHours+" ч "+eta.Minutes+" мин" :
                eta.TotalMinutes>=1 ? eta.Minutes+" мин "+eta.Seconds+" с" : eta.Seconds+" с");
        }
        else if (!startup) footer = active ? folder : (failed ? "Повторите попытку после устранения ошибки" :
            percent == 100 && data != null ? "Скачано  ·  " + Transfer.Format(data.Received) : "RF Online 4.55   ·   Обновление сервера");
        Write(g,footer,26,380,startup ? 606 : 423,38,14,Muted);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); hint.Dispose(); }
        base.Dispose(disposing);
    }
}

internal class UpdateWindow : Form
{
    protected readonly TransferPanel panel;
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int enabled=1;
        if (Environment.OSVersion.Version.Major >= 6 && DwmSetWindowAttribute(Handle,20,ref enabled,4)!=0)
            DwmSetWindowAttribute(Handle,19,ref enabled,4);
    }
    protected UpdateWindow(string folder,bool startup)
    {
        Text = "RF Online 4.55  —  "+(startup ? "Запуск сервера" : "Обновление сервера");
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowIcon = false;
        BackColor = Color.FromArgb(16,23,34);
        using (var g = CreateGraphics())
        {
            float scale = Math.Min(g.DpiX/96f, (Screen.FromControl(this).WorkingArea.Height-60)/438f);
            ClientSize = new Size((int)(660*scale),(int)(438*scale));
        }
        panel = new TransferPanel(folder,startup);
        Controls.Add(panel);
    }
    protected Button RetryButton()
    {
        float s = ClientSize.Width/660f;
        var b = new Button { Text = "Проверить снова", Visible = false, FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(84,223,209), ForeColor = BackColor, Cursor = Cursors.Hand,
            Font = new Font("Segoe UI Semibold",14*s,GraphicsUnit.Pixel),
            Bounds = new Rectangle((int)(466*s),(int)(380*s),(int)(166*s),(int)(38*s)) };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(128,244,227);
        panel.Controls.Add(b);
        return b;
    }
}
