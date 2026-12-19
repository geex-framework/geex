using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenshotAnnotate;

sealed class Plan
{
    public int Version { get; set; } = 1;
    public string SourceSha256 { get; set; }
    public int[] Size { get; set; }
    public int Start { get; set; } = 1;
    public bool Numbered { get; set; } = true;
    public string Color { get; set; } = "#FA5151";
    public int? FontSize { get; set; }
    public int? Stroke { get; set; }
    public int? Wrap { get; set; }
    public int[][] Avoid { get; set; } = Array.Empty<int[]>();
    public Mark[] Items { get; set; }
}

sealed class Mark
{
    public int[] Target { get; set; }
    public string Text { get; set; }
    public int[] Label { get; set; }
    public string Color { get; set; }
    public bool Frame { get; set; } = true;
    public bool Arrow { get; set; } = true;
}

public static class Renderer
{
    static readonly JsonSerializerOptions Json = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    internal static Color Ink(string hex)
    {
        if (hex?.Length != 7 || hex[0] != '#' ||
            !int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
            throw new ArgumentException("Expected a color such as #FA5151.");
        return Color.FromArgb(unchecked((int)0xff000000) | rgb);
    }

    public static string Run(string source, string input, string output)
    {
        string data = Path.ChangeExtension(output, ".json");
        if (!string.Equals(Path.GetExtension(output), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("OutFile must end in .png.");
        if (File.Exists(output) || File.Exists(data) || Directory.Exists(output) || Directory.Exists(data))
            throw new IOException("Output PNG or JSON already exists. Choose a new file name.");

        var plan = JsonSerializer.Deserialize<Plan>(File.ReadAllText(input), Json);
        if (plan?.Version != 1 || plan.Items == null || plan.Items.Any(it => it == null) || plan.Avoid == null)
            throw new ArgumentException("Expected a version 1 plan with an items array.");
        if (plan.Start < 1 || (long)plan.Start + plan.Items.Length > int.MaxValue)
            throw new ArgumentException("Invalid start number.");

        using var stream = File.OpenRead(source);
        string hash = Convert.ToHexString(SHA256.HashData(stream));
        if (plan.SourceSha256 != null && !string.Equals(plan.SourceSha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Source hash mismatch. Supply the original screenshot for this JSON.");
        stream.Position = 0;
        using var original = new Bitmap(stream);
        if (!original.RawFormat.Equals(ImageFormat.Png) && !original.RawFormat.Equals(ImageFormat.Jpeg) &&
            !original.RawFormat.Equals(ImageFormat.Bmp))
            throw new ArgumentException("Use a PNG, JPEG or BMP screenshot.");
        int w = original.Width, h = original.Height;
        if (plan.Size != null && !plan.Size.SequenceEqual(new[] {w,h}))
            throw new ArgumentException($"Expected original screenshot size {w}x{h}. Check spec.size.");
        plan.SourceSha256 = hash;
        plan.Size = new[] {w,h};
        plan.FontSize ??= Math.Clamp(Math.Min(w/60,h/50),16,32);
        int em = plan.FontSize.Value;
        if (em is < 10 or > 160) throw new ArgumentException("fontSize must be 10..160 px.");
        plan.Stroke ??= Math.Max(2, em/5);
        plan.Wrap ??= Math.Min(em*23, Math.Max(em*6,w/2));
        if (plan.Stroke is < 1 or > 32 || plan.Wrap < em*2 || plan.Wrap > 20000)
            throw new ArgumentException("Invalid stroke (1..32) or wrap (2 x fontSize..20000).");
        Ink(plan.Color);

        var originalPixels = Bytes(original);
        using var layer = new Bitmap(w,h,PixelFormat.Format32bppArgb);
        using var font = new Font("Microsoft YaHei UI", em, FontStyle.Regular, GraphicsUnit.Pixel);
        if (!font.Name.Contains("YaHei", StringComparison.OrdinalIgnoreCase) && !font.Name.Contains("雅黑"))
            throw new InvalidOperationException("Microsoft YaHei UI is required for CJK labels.");

        Placement[] placed;
        using (var g = Graphics.FromImage(layer))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var layout = new Layout(plan, originalPixels, g, font);
            placed = layout.Arrange();
            foreach (var entry in placed) Paint(g, font, entry, plan.Stroke.Value);
        }

        byte[] mask = Bytes(layer);
        foreach (var rect in plan.Avoid)
            for (int y=rect[1]; y<rect[1]+rect[3]; y++)
                for (int x=rect[0]; x<rect[0]+rect[2]; x++)
                    if (mask[4*(y*w+x)+3] != 0)
                        throw new InvalidOperationException($"Paint reached a protected region at {x},{y}. Check targets.");

        // The layer's actual alpha defines the only pixels allowed to change.
        byte[] expected = (byte[])originalPixels.Clone();
        int painted = 0;
        for (int i=0; i<mask.Length; i+=4)
        {
            int a = mask[i+3];
            if (a == 0) continue;
            painted++;
            int front = a*255, back = expected[i+3]*(255-a), total = front+back;
            for (int k=0; k<3; k++)
                expected[i+k] = (byte)((mask[i+k]*front + expected[i+k]*back + total/2)/total);
            expected[i+3] = (byte)((total+127)/255);
        }
        if (plan.Items.Length > 0 && painted == 0) throw new InvalidOperationException("Empty annotation layer.");

        using var result = new Bitmap(w,h,PixelFormat.Format32bppArgb);
        Bytes(result, expected);
        using var encoded = new MemoryStream();
        result.Save(encoded, ImageFormat.Png);
        encoded.Position = 0;
        using var check = new Bitmap(encoded);
        if (check.Size != original.Size) throw new InvalidDataException("PNG dimensions changed.");
        byte[] actual = Bytes(check);
        int changed = 0, outsideChanges = 0;
        for (int i=0; i<actual.Length; i+=4)
        {
            if (actual.AsSpan(i,4).SequenceEqual(originalPixels.AsSpan(i,4))) continue;
            changed++;
            if (mask[i+3]==0) outsideChanges++;
        }
        if (outsideChanges!=0 || !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidDataException($"PNG pixel verification failed. Changes outside layer: {outsideChanges}.");
        if (plan.Items.Length>0 && changed==0)
            throw new InvalidOperationException("No visible annotation. Check the colors.");

        byte[] editData = JsonSerializer.SerializeToUtf8Bytes(plan, Json);
        using (var png = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
        using (var json = new FileStream(data, FileMode.CreateNew, FileAccess.Write))
        {
            encoded.WriteTo(png);
            json.Write(editData);
        }
        return JsonSerializer.Serialize(new {
            png=output, json=data, size=plan.Size, painted, changed, outsideChanges,
            labels=placed.Select(p => new {
                number=plan.Numbered ? (int?)p.Number : null, text=p.Item.Text,
                bounds=new[]{p.Box.X,p.Box.Y,p.Box.Width,p.Box.Height}, contrastPanel=p.Panel.HasValue
            })
        }, Json);
    }

    static byte[] Bytes(Bitmap bmp, byte[] write = null)
    {
        var rect = new Rectangle(0,0,bmp.Width,bmp.Height);
        int stride = checked(rect.Width*4);
        var buffer = write ?? new byte[checked(stride*rect.Height)];
        var bits = bmp.LockBits(rect, write==null ? ImageLockMode.ReadOnly : ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try {
            for (int y=0; y<rect.Height; y++) {
                var row = IntPtr.Add(bits.Scan0,y*bits.Stride);
                if (write==null) Marshal.Copy(row,buffer,y*stride,stride);
                else Marshal.Copy(buffer,y*stride,row,stride);
            }
        } finally { bmp.UnlockBits(bits); }
        return buffer;
    }

    static void Paint(Graphics g, Font font, Placement p, int stroke)
    {
        using var ink = new SolidBrush(p.Ink);
        if (p.Item.Frame)
        {
            var r = p.Target;
            using var pen = new Pen(p.Ink,stroke) { LineJoin=LineJoin.Round };
            float inset=(stroke+1)*.5f;
            g.DrawRectangle(pen,r.X+inset,r.Y+inset,r.Width-stroke-1,r.Height-stroke-1);
        }
        if (p.Item.Arrow)
        {
            PointF s=p.Tail, t=p.Tip;
            float dx=t.X-s.X, dy=t.Y-s.Y;
            float len=MathF.Sqrt(dx*dx+dy*dy);
            dx/=len;
            dy/=len;
            float head=Math.Min(len*.4f,font.Size*1.55f);
            PointF At(float back,float side) => new(t.X-dx*back-dy*side,t.Y-dy*back+dx*side);
            float tail=Math.Min(stroke*.24f,head*.1f);
            g.FillPolygon(ink, new[] { At(len,tail),At(head,.17f*head),At(head,.42f*head),
                t,At(head,-.42f*head),At(head,-.17f*head),At(len,-tail) });
        }
        if (p.Panel is Color bg)
        {
            using var backing = new SolidBrush(bg);
            using var path = new GraphicsPath();
            var b = p.Box;
            int d=Math.Max(4,(int)font.Size/2);
            path.AddArc(b.Left,b.Top,d,d,180,90);
            path.AddArc(b.Right-d,b.Top,d,d,270,90);
            path.AddArc(b.Right-d,b.Bottom-d,d,d,0,90);
            path.AddArc(b.Left,b.Bottom-d,d,d,90,90);
            path.CloseFigure();
            g.FillPath(backing,path);
        }
        int pad=(int)font.Size/2;
        using var format=StringFormat.GenericTypographic;
        for (int i=0;i<p.Lines.Length;i++)
            g.DrawString(p.Lines[i],font,ink,p.Box.Left+pad,p.Box.Top+pad+i*font.Height,format);
    }
}
