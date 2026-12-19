using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace ScreenshotAnnotate;

sealed record Placement(Mark Item, int Number, Rectangle Target, Color Ink, string[] Lines,
                        Rectangle Box, PointF Tail, PointF Tip, Color? Panel);

sealed class Layout
{
    readonly Plan plan;
    readonly byte[] pixels;
    readonly Graphics graphics;
    readonly Font font;
    readonly int w,h,em,margin;
    readonly Rectangle[] targets;
    readonly List<Rectangle> occupied = new();

    public Layout(Plan plan, byte[] pixels, Graphics graphics, Font font)
    {
        this.plan=plan;
        this.pixels=pixels;
        this.graphics=graphics;
        this.font=font;
        w=plan.Size[0];
        h=plan.Size[1];
        em=(int)font.Size;
        margin=Math.Max(3,em/3);
        targets=plan.Items.Select((item,i)=>Rect(item.Target,$"items[{i}].target")).ToArray();
        occupied.AddRange(plan.Avoid.Select((r,i)=>Rect(r,$"avoid[{i}]")));
        foreach (var r in targets)
            if (occupied.Any(r.IntersectsWith)) throw new ArgumentException($"Target {r} overlaps an avoid rectangle.");
    }

    Rectangle Rect(int[] r,string name)
    {
        if (r?.Length!=4 || r[0]<0 || r[1]<0 || r[2]<=0 || r[3]<=0 || r[0]>w-r[2] || r[1]>h-r[3])
            throw new ArgumentException($"{name} must be [x,y,width,height] inside {w}x{h}.");
        return new Rectangle(r[0],r[1],r[2],r[3]);
    }

    public Placement[] Arrange()
    {
        var placements = new Placement[targets.Length];
        var order = Enumerable.Range(0,targets.Length).OrderBy(i=>plan.Items[i].Label==null)
            .ThenByDescending(i=>plan.Items[i].Text?.Length ?? 0);
        foreach (var i in order)
        {
            Mark item=plan.Items[i];
            Rectangle target=targets[i];
            int number=plan.Start+i;
            if (string.IsNullOrWhiteSpace(item.Text)) throw new ArgumentException($"Missing text for #{number}.");
            if (item.Frame && Math.Min(target.Width,target.Height) <= plan.Stroke.Value+2)
                throw new ArgumentException($"Target #{number} too small for stroke. Add padding or disable frame.");
            var ink=Renderer.Ink(item.Color ?? plan.Color);
            string[] lines=Wrap((plan.Numbered ? $"{number}. " : "")+item.Text, out Size size);
            Placement best=null;
            double lowest=double.MaxValue;
            foreach (var box in Candidates(target,size,item.Label))
            {
                if (box.Left<0 || box.Top<0 || box.X>w-box.Width || box.Y>h-box.Height)
                    continue;
                var reserved=Rectangle.Inflate(box,margin,margin);
                if (targets.Any(reserved.IntersectsWith) || occupied.Any(reserved.IntersectsWith)) continue;
                PointF from=Center(box), to=Center(target);
                PointF tail=Edge(box,to,0), tip=Edge(target,from,em*.45f);
                double length=Distance(tail,tip);
                double pathCost=0;
                if (item.Arrow)
                {
                    if (length < em*1.4 || Distance(tip,to)>=Distance(tail,to) ||
                        !ClearPath(tail,tip,i,out pathCost)) continue;
                }
                var (cost,panel)=Readability(box,ink);
                double wanted=item.Arrow ? em*8 : em;
                cost+=Math.Abs(length-wanted)/em + pathCost;
                if (cost>=lowest) continue;
                lowest=cost;
                best=new Placement(item,number,target,ink,lines,box,tail,tip,panel);
            }
            if (best==null)
                throw new InvalidOperationException($"No clear placement for #{number}. Adjust label [x,y], wrap, fontSize or split the annotations.");
            placements[i]=best;
            occupied.Add(best.Box);
            if (item.Arrow) occupied.AddRange(Route(best.Tail,best.Tip));
        }
        return placements;
    }

    string[] Wrap(string text,out Size size)
    {
        using var format=StringFormat.GenericTypographic;
        format.FormatFlags|=StringFormatFlags.MeasureTrailingSpaces;
        int Measure(string s) => (int)Math.Ceiling(graphics.MeasureString(s,font,int.MaxValue,format).Width);
        int limit=Math.Min(plan.Wrap.Value,w-em-2*margin);
        var lines=new List<string>();
        foreach (string row in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line="";
            var elements=StringInfo.GetTextElementEnumerator(row);
            while (elements.MoveNext())
            {
                string next=elements.GetTextElement();
                if (Measure(line+next)>limit && line.Length>0)
                {
                    int split=line.LastIndexOf(' ');
                    bool word=split>line.Length/2 && char.IsAsciiLetterOrDigit(next[0]) &&
                              char.IsAsciiLetterOrDigit(line[^1]);
                    lines.Add((word ? line[..split] : line).TrimEnd());
                    line=word ? line[(split+1)..] : "";
                }
                if (line.Length>0 || !string.IsNullOrWhiteSpace(next)) line+=next;
            }
            lines.Add(line);
        }
        size=new Size(lines.Max(Measure)+em,lines.Count*font.Height+em);
        if (size.Width>w || size.Height>h)
            throw new ArgumentException("Label exceeds the canvas. Shorten it or adjust fontSize / wrap.");
        return lines.ToArray();
    }

    IEnumerable<Rectangle> Candidates(Rectangle target,Size size,int[] manual)
    {
        if (manual!=null)
        {
            if (manual.Length!=2) throw new ArgumentException("label must be [x,y].");
            yield return new Rectangle(new Point(manual[0],manual[1]),size);
            yield break;
        }
        var unique=new HashSet<Point>();
        int Inset(int p,int available)
        {
            int border=Math.Min(margin,available/2);
            return Math.Clamp(p,border,available-border);
        }
        var directions = new (int dx,int dy)[]{(1,-1),(-1,-1),(1,1),(-1,1),(0,-1),(0,1),(1,0),(-1,0)};
        foreach (int step in new[]{6,8,4,3,10,2,13,1,17,23,31,42})
        foreach (var (dx,dy) in directions)
        {
            int Axis(int side,int min,int max,int extent) => side switch {
                -1=>min-step*em-extent, 1=>max+step*em, _=>(min+max-extent)/2
            };
            int x=Axis(dx,target.Left,target.Right,size.Width);
            int y=Axis(dy,target.Top,target.Bottom,size.Height);
            var at=new Point(Inset(x,w-size.Width),Inset(y,h-size.Height));
            if (unique.Add(at)) yield return new Rectangle(at,size);
        }
    }

    static PointF Center(Rectangle r) => new(r.Left+r.Width*.5f,r.Top+r.Height*.5f);
    static float Distance(PointF a,PointF b) => MathF.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));

    static PointF Edge(Rectangle r,PointF other,float gap)
    {
        var c=Center(r);
        float dx=other.X-c.X, dy=other.Y-c.Y;
        // Measure the gap perpendicular to the edge, even for shallow arrows on wide buttons.
        float scale=.5f/Math.Max(Math.Abs(dx)/(r.Width+2*gap),Math.Abs(dy)/(r.Height+2*gap));
        return new PointF(c.X+dx*scale,c.Y+dy*scale);
    }

    // Reserve a wider corridor near the arrowhead, including the intervals between samples.
    IEnumerable<Rectangle> Route(PointF tail,PointF tip)
    {
        float length=Distance(tail,tip);
        int steps=Math.Max(1,(int)Math.Ceiling(length/margin));
        for (int i=0;i<=steps;i++)
        {
            float t=(float)i/steps;
            int x=(int)Math.Round(tip.X+(tail.X-tip.X)*t), y=(int)Math.Round(tip.Y+(tail.Y-tip.Y)*t);
            int radius=margin+(int)Math.Ceiling(em*(t*length<=2*em ? .66f : .28f));
            yield return new Rectangle(x-radius,y-radius,2*radius+1,2*radius+1);
        }
    }

    bool ClearPath(PointF tail,PointF tip,int index,out double cost)
    {
        cost=0;
        foreach (var r in Route(tail,tip))
        {
            if (occupied.Any(r.IntersectsWith)) return false;
            for (int i=0;i<targets.Length;i++)
                if (i!=index && r.IntersectsWith(targets[i])) return false;
            int x=r.Left+r.Width/2,y=r.Top+r.Height/2;
            if (x<0 || x>=w || y<0 || y>=h) return false;
            if (EdgeStrength(x,y)>28) cost+=.8;
        }
        return true;
    }

    int Brightness(int x,int y)
    {
        int i=(y*w+x)*4;
        return (pixels[i]*29+pixels[i+1]*150+pixels[i+2]*77)>>8;
    }

    int EdgeStrength(int x,int y)
    {
        int b=Brightness(x,y);
        return Math.Max(Math.Abs(b-Brightness(Math.Max(0,x-2),y)),
                        Math.Abs(b-Brightness(x,Math.Max(0,y-2))));
    }

    // Penalize existing UI detail. Use a contrasting backing only where plain ink is hard to read.
    (double cost,Color? panel) Readability(Rectangle box,Color ink)
    {
        int count=0,edges=0,transparent=0;
        double light=0;
        int step=Math.Max(2,em/6);
        for (int y=box.Top;y<box.Bottom;y+=step)
        for (int x=box.Left;x<box.Right;x+=step)
        {
            count++;
            light+=Brightness(x,y);
            if (EdgeStrength(x,y)>24) edges++;
            if (pixels[4*(y*w+x)+3]<230) transparent++;
        }
        double detail=(double)edges/count;
        int luma=(ink.R*77+ink.G*150+ink.B*29)>>8;
        bool backing=detail>.035 || transparent>0 || Math.Abs(luma-light/count)<95;
        Color? panel=backing ? (luma>=108 ? Color.FromArgb(16,18,23) : Color.White) : null;
        return (detail*180+(backing ? 2 : 0),panel);
    }
}
