using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    private static double CurvedProgress(double height, double leadingEdge) =>
        NbaMeterGeometry.FillFraction(.96 * height - leadingEdge, NbaMeterGeometry.SpanFromRibbon(height));
    // The tilted target cap locates the curved meter and fixes its orientation.
    // Measure the bottom-connected bright strip against its own gray rails.
    private Measurement? ReadCurvedFill(MeterPixels pixels, int width, int height, int stride, Cap cap, double hue,
        bool recoverMutedEdge = false)
    {
        int background = recoverMutedEdge ? CapBackground(pixels, width, height, stride, cap) : 0;
        bool CapPixel(byte b, byte g, byte r)
        {
            int high = Math.Max(r, Math.Max(g,b)), low = Math.Min(r, Math.Min(g,b));
            if (high < 100) return false;
            // Only refine an existing strong seed. A muted boundary still needs
            // both the configured hue and more green than the local background.
            if (high - low < 40 && (!recoverMutedEdge || high - low < 18 || 2*g-r-b < Math.Max(30, background + 24))) return false;
            double difference = Math.Abs(Hue(r,g,b)-hue);
            return Math.Min(difference,360-difference) <= settings.ColorToleranceDegrees;
        }
        double sx=0, sy=0, xx=0, xy=0, yy=0;
        int n=0;
        for (int y=cap.Top;y<=cap.Bottom;y++) for (int x=cap.Left;x<=cap.Right;x++)
        {
            int i=y*stride+4*x;
            if (!CapPixel(pixels[i],pixels[i+1],pixels[i+2])) continue;
            double dx=x-cap.Left, dy=y-cap.Top;
            sx+=dx; sy+=dy; xx+=dx*dx; xy+=dx*dy; yy+=dy*dy; n++;
        }
        if (n<10) return null;
        sx/=n; sy/=n; xx=xx/n-sx*sx; xy=xy/n-sx*sy; yy=yy/n-sy*sy;
        double spread=Math.Sqrt((xx-yy)*(xx-yy)+4*xy*xy);
        if (xx+yy+spread < 2*(xx+yy-spread)) return null;
        double angle=.5*Math.Atan2(2*xy,xx-yy), vx=Math.Cos(angle), vy=Math.Sin(angle);
        double tilt=-vy/vx;
        if (Math.Abs(tilt) is < .3 or > 1.8) return null;
        double min=double.PositiveInfinity,max=double.NegativeInfinity;
        for (int y=cap.Top;y<=cap.Bottom;y++) for (int x=cap.Left;x<=cap.Right;x++)
        {
            int i=y*stride+4*x;
            if (!CapPixel(pixels[i],pixels[i+1],pixels[i+2])) continue;
            double along=(x-cap.Left)*vx+(y-cap.Top)*vy;
            min=Math.Min(min,along); max=Math.Max(max,along);
        }
        double bar=max-min+1, side=Math.Sign(tilt), cx=cap.Left+sx, cy=cap.Top+sy;
        double h = _shape.RibbonHeight;
        if (cy + .96 * h >= height) return null;
        // The cap is a location hint only. Try small translations of the
        // same ribbon for a partial or merged patch, never a different scale.
        foreach (double offset in (ReadOnlySpan<double>)[0, -.18, .18])
        {
            double y = cy + offset * _shape.Bar;
            if (ReadRibbon(pixels, width, height, stride, cx + side * .69 * (y - cy), y,
                side, _shape.Bar, h, verifyOutline: offset != 0 || bar / _shape.Bar is < .75 or > 1.3,
                out _) is { } measured) return measured;
        }
        return null;
    }

    private Measurement? ReadRibbon(MeterPixels pixels, int width, int height, int stride,
        double cx, double cy, double side, double bar, double nominal, bool verifyOutline, out double railScore)
    {
        railScore = 0;
        int first=(int)Math.Ceiling(.06*nominal), last=(int)(1.24*nominal);
        // Sample the shade on both rails. Chroma and the continuous bright strip below
        // reject green court text and the detached white tempo tick next to the cap.
        Span<int> histogram=stackalloc int[256];
        histogram.Clear();
        for(int row=first;row<=last;row+=2)
        {
            double t=row/nominal;
            if(t<.16 || t>.88)continue;
            var (x,dx,dy)=CrossSection(t);
            foreach(double offset in (ReadOnlySpan<double>)[-.45,-.33,.33,.45])
            {
                var sample=Pixel(pixels,width,height,stride,x+dx*offset,cy+row+dy*offset);
                if(sample.Chroma<25 || sample.Luma is >= 62 and <= 168 &&
                    TintReduced(pixels,width,height,stride,x,cy+row,dx,dy,offset,sample.Chroma))
                    histogram[(int)Math.Round(sample.Luma)]++;
            }
        }
        int shade=0,bestCount=0;
        for(int level=66;level<=164;level++)
        {
            int count=0; for(int i=level-3;i<=level+3;i++)count+=histogram[i];
            if(count>bestCount){bestCount=count;shade=level;}
        }
        if(bestCount==0)return null;
        double hue = Hue(settings.TargetRed, settings.TargetGreen, settings.TargetBlue);
        int covered=0, body=0, silhouetteRows=0, bodyRows=0, start=-1, end=-1, litRows=0, bestStart=0, bestEnd=0, bestLit=0, unread=0;
        bool inWindow=false;
        int gap=Math.Max(3,(int)Math.Round(bar*.20));
        Span<bool> rail=stackalloc bool[11];
        ReadOnlySpan<double> offsets=[-.60,-.45,-.33,-.22,-.10,0,.10,.22,.33,.45,.60];
        for(int row=first;row<=last;row++)
        {
            double t=row/nominal;
            var (x,dx,dy)=CrossSection(t);
            int bright=0;
            for(int i=0;i<offsets.Length;i++)
            {
                var v=Pixel(pixels,width,height,stride,x+dx*offsets[i],cy+row+dy*offsets[i]);
                bool gray = Math.Abs(v.Luma-shade)<10;
                bool lit = i is >=3 and <=7 && v.Luma>=Math.Max(136,shade+37);
                bool neutral = v.Chroma<25 || (gray || lit) &&
                    TintReduced(pixels,width,height,stride,x,cy+row,dx,dy,offsets[i],v.Chroma);
                rail[i]=gray && neutral;
                if(lit && neutral)bright++;
            }
            // A large green window replaces the upper rails with its own color.
            // Those rows neither support nor contradict the gray ribbon below.
            // The shadow beside the fill can match the rail shade on one side.
            bool rails = (rail[1]||rail[2]||rail[3]) && (rail[7]||rail[8]||rail[9]);
            bool window = t <= DeepestWindow && !rails && TargetAt(pixels, row, -1) && TargetAt(pixels, row, 1);
            if (window)
            {
                // The tempo tick lies across the window. With the window's
                // color on both sides of it, its rows are part of the window.
                if (inWindow && unread <= TickLength * nominal) { bodyRows -= unread; covered += unread; }
                inWindow = true;
                unread = 0;
            }
            if (window && t >= .16) covered++;
            else if(t is >=.16 and <=.88)
            {
                bodyRows++;
                if(rails)
                {
                    inWindow = false;
                    body++;
                    if (verifyOutline && HasRailOutline(pixels, width, height, stride, x, cy + row, dx, dy, shade))
                        silhouetteRows++;
                }
                else unread++;
            }
            if(bright<2 || !(window||rail[0]||rail[1]||rail[2]||rail[8]||rail[9]||rail[10]))continue;
            if(start<0 || row-end>gap){start=row;litRows=0;}
            end=row;litRows++;
            if(t is >.83 and <1.12 && litRows>=5 && end-start>=Math.Max(4,.38*bar) && litRows>bestLit)
            {bestStart=start;bestEnd=end;bestLit=litRows;}
        }
        double confidence=body/(double)Math.Max(1,bodyRows);
        if (covered > 1.8 * bodyRows) return null;
        if (verifyOutline)
        {
            if (confidence < .78 || silhouetteRows < .65 * bodyRows) return null;
            railScore = (confidence + (double)silhouetteRows/bodyRows) / 2;
        }
        if(bestLit==0 || confidence<.72 || bestLit<(bestEnd-bestStart+1)*.8)return null;
        double leadingEdge = bestStart;
        if (bestStart > first)
        {
            // Only interpolate the already verified, bottom-connected leading edge.
            // The center and two neighbors must give a rising luminance crossing.
            double threshold = Math.Max(136, shade + 37);
            double before = EdgeLuma(pixels, width, height, stride, bestStart - 1);
            double after = EdgeLuma(pixels, width, height, stride, bestStart);
            // Existing reference sweeps use the first bright row. Center the
            // fractional correction on that row to keep the same timing origin.
            if (before < threshold && after >= threshold && after - before >= 8)
                leadingEdge = bestStart - .5 + (threshold - before) / (after - before);
        }
        // The strip's end locates the foot. Even this provisional candidate
        // has the graphic's fixed dimensions, independent of the color seed.
        double shift = bestEnd - .96 * nominal;
        double progress = CurvedProgress(nominal, leadingEdge - shift);
        double left=Math.Max(0,cx-(side<0?.27:.10)*nominal-bar);
        double right=Math.Min(width,cx+(side>0?.27:.10)*nominal+bar);
        double top=Math.Max(0,cy-bar),bottom=Math.Min(height,cy+nominal+bar);
        return new Measurement(new VisionCrop(left/width,top/height,(right-left)/width,(bottom-top)/height),
            progress,confidence,nominal,cx,cy,side*.19*nominal,-side*.07*nominal,bar)
            { MeasuredFill = true, FillTopFromCap = leadingEdge, FootOffsetPx = shift };

        // The fill casts a dark shadow on one rail, so look across its width.
        bool TargetAt(MeterPixels data, int row, int edge)
        {
            var (x,dx,dy) = CrossSection(row / nominal);
            foreach (double offset in (ReadOnlySpan<double>)[.38, .46, .54])
                if (MatchesCap(data, PixelOffset(width, height, stride, x + edge * dx * offset, cy + row + edge * dy * offset), hue)) return true;
            return false;
        }

        double EdgeLuma(MeterPixels data, int w, int h, int pitch, int row)
        {
            var (x,dx,dy) = CrossSection(row / nominal);
            double y = cy + row;
            return (BilinearLuma(data,w,h,pitch,x,y) +
                BilinearLuma(data,w,h,pitch,x-.1*dx,y-.1*dy) +
                BilinearLuma(data,w,h,pitch,x+.1*dx,y+.1*dy)) / 3;
        }

        (double X,double Dx,double Dy) CrossSection(double t)
        {
            double slope=side*(.76*(1-2*t)-.07);
            double dx=bar/Math.Sqrt(1+slope*slope);
            return (cx+side*nominal*(.76*t*(1-t)-.07*t),dx,-slope*dx);
        }
    }

    // On mid-gray courts the ground beyond the shadow can match the rail
    // shade on both sides. The narrow bright rim and the dark band just
    // outside it are still visible. Require that pair on both curved edges.
    private static bool HasRailOutline(MeterPixels pixels, int width, int height, int stride,
        double x, double y, double dx, double dy, double shade)
    {
        if (OutsideRails(pixels, width, height, stride, x, y, dx, dy, shade, .78) ||
            OutsideRails(pixels, width, height, stride, x, y, dx, dy, shade, 1.15)) return true;
        return HasRim(pixels, -dx, -dy) && HasRim(pixels, dx, dy);

        bool HasRim(MeterPixels data, double nx, double ny)
        {
            double brightest = shade;
            for (double offset = .44; offset <= .90; offset += .055)
            {
                var pixel = Pixel(data, width, height, stride, x + offset * nx, y + offset * ny);
                if (offset <= .70 && pixel.Chroma < 32 && pixel.Luma > brightest) brightest = pixel.Luma;
                if (brightest > shade + 9 && brightest - pixel.Luma >= 23) return true;
            }
            return false;
        }
    }

    private static bool OutsideRails(MeterPixels pixels, int width, int height, int stride,
        double x, double y, double dx, double dy, double shade, double radius)
    {
        var left = Pixel(pixels, width, height, stride, x - dx * radius, y - dy * radius);
        var right = Pixel(pixels, width, height, stride, x + dx * radius, y + dy * radius);
        return (Math.Abs(left.Luma - shade) > 15 || left.Chroma > 30) &&
            (Math.Abs(right.Luma - shade) > 15 || right.Chroma > 30);
    }
}
