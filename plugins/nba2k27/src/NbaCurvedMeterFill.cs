using EliteScriptStudio.Core;

namespace EliteScriptStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    private static double CurvedProgress(double height, double leadingEdge) =>
        Math.Clamp((.96 * height - leadingEdge) / (.90 * height), 0, 1);
    // The tilted target cap locates the curved meter and fixes its orientation.
    // Measure the bottom-connected bright strip against its own gray rails.
    private Measurement? ReadCurvedFill(ReadOnlySpan<byte> pixels, int width, int height, int stride, Cap cap, double hue,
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
        double knownHeight = Rails?.HeightPx ?? (_sessionMeasuredFill ? _sessionHeight : 0);
        double knownBar = Rails?.ThicknessPx ?? bar;
        if (_previous is { MeasuredFill: true, InferredCap: false } prior && Math.Abs(cx-prior.TargetX)<width*.04 &&
            Math.Abs(cy-prior.TargetY)<height*.04 &&
            Math.Sign(prior.Bow) == side)
        {
            knownBar = Rails is { } saved && Math.Abs(prior.Height / saved.HeightPx - 1) <= .08
                ? saved.ThicknessPx : prior.Thickness;
            knownHeight = prior.Height;
        }
        // Prefer the verified scale, even when the cap has shrunk. A stale hint
        // cannot rule out a genuine camera change or make a weak rail fit pass.
        if (knownHeight > 0)
        {
            foreach (double scale in (ReadOnlySpan<double>)[1, .96, 1.04, .92, 1.08])
            {
                double h = knownHeight * scale;
                if (cy + 1.24 * h >= height || h < height * .035 || h > height * .38) continue;
                if (ReadRibbon(pixels, width, height, stride, cx, cy, side, knownBar, h,
                    verifyOutline: scale != 1 || bar / knownBar is < .75 or > 1.3, out _) is { } measured)
                    return measured;
            }
        }
        // Bootstrap only when no measured shape fits the pixels.
        double nominal=bar*8.2;
        if (nominal<height*.035 || nominal>height*.38 || cy+nominal*1.24>=height) return null;
        return ReadRibbon(pixels, width, height, stride, cx, cy, side, bar, nominal, verifyOutline: false, out _);
    }

    private static Measurement? ReadRibbon(ReadOnlySpan<byte> pixels, int width, int height, int stride,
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
        int body=0, silhouetteRows=0, bodyRows=0, start=-1, end=-1, litRows=0, bestStart=0, bestEnd=0, bestLit=0;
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
            if(t is >=.16 and <=.88)
            {
                bodyRows++;
                if((rail[1]||rail[2]||rail[3]) && (rail[7]||rail[8]||rail[9]))
                {
                    body++;
                    if (verifyOutline && HasRailOutline(pixels, width, height, stride, x, cy + row, dx, dy, shade))
                        silhouetteRows++;
                }
            }
            if(bright<2 || !(rail[0]||rail[1]||rail[2]||rail[8]||rail[9]||rail[10]))continue;
            if(start<0 || row-end>gap){start=row;litRows=0;}
            end=row;litRows++;
            if(t is >.83 and <1.12 && litRows>=5 && end-start>=Math.Max(4,.38*bar) && litRows>bestLit)
            {bestStart=start;bestEnd=end;bestLit=litRows;}
        }
        double confidence=body/(double)Math.Max(1,bodyRows);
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
        double measuredHeight=bestEnd/.96, progress=CurvedProgress(measuredHeight,leadingEdge);
        double left=Math.Max(0,cx-(side<0?.27:.10)*measuredHeight-bar);
        double right=Math.Min(width,cx+(side>0?.27:.10)*measuredHeight+bar);
        double top=Math.Max(0,cy-bar),bottom=Math.Min(height,cy+measuredHeight+bar);
        return new Measurement(new VisionCrop(left/width,top/height,(right-left)/width,(bottom-top)/height),
            progress,confidence,measuredHeight,cx,cy,side*.19*measuredHeight,-side*.07*measuredHeight,bar)
            { MeasuredFill = true, FillTopFromCap = leadingEdge };

        double EdgeLuma(ReadOnlySpan<byte> data, int w, int h, int pitch, int row)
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
    private static bool HasRailOutline(ReadOnlySpan<byte> pixels, int width, int height, int stride,
        double x, double y, double dx, double dy, double shade)
    {
        if (OutsideRails(pixels, width, height, stride, x, y, dx, dy, shade, .78) ||
            OutsideRails(pixels, width, height, stride, x, y, dx, dy, shade, 1.15)) return true;
        return HasRim(pixels, -dx, -dy) && HasRim(pixels, dx, dy);

        bool HasRim(ReadOnlySpan<byte> data, double nx, double ny)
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

    private static bool OutsideRails(ReadOnlySpan<byte> pixels, int width, int height, int stride,
        double x, double y, double dx, double dy, double shade, double radius)
    {
        var left = Pixel(pixels, width, height, stride, x - dx * radius, y - dy * radius);
        var right = Pixel(pixels, width, height, stride, x + dx * radius, y + dy * radius);
        return (Math.Abs(left.Luma - shade) > 15 || left.Chroma > 30) &&
            (Math.Abs(right.Luma - shade) > 15 || right.Chroma > 30);
    }
}
