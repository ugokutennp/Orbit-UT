using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Orbit.Core;
using Windows.Foundation;
using Windows.System;

namespace Orbit;

public sealed partial class MapView : UserControl
{
    // Keep the bitmap, the observation bars and their legend in sync.
    private readonly record struct MapColors(int Surface, int MinorGrid, int MajorGrid,
        int Low, int Medium, int High, int Keyframe, int Selection);
    private static readonly MapColors Light = new(0xF8FAFD, 0xE6EBF1, 0xCED9E5,
        0x2280F4, 0x009D83, 0xF65E16, 0xA454F6, 0x182637);
    private static readonly MapColors Dark = new(0x121A24, 0x1E2B3A, 0x293B50,
        0x7097C5, 0x36CFBD, 0xFEC566, 0xE5CBFF, 0xFFFFFF);
    private MapColors _colors;
    private (int Low, int Medium, int High) _counts;
    private MapGeometry? _data;
    internal MapGeometry? Geometry => _data;
    private (Vector3 World, int Observations)? _selection;
    private bool _dragged, _pan, _queued;
    private uint? _pointer;
    private Point _start, _last;
    private Vector3 _center;
    private float _range, _yaw, _tilt, _zoom = 1, _dx, _dy;
    private float _scale;
    private float _cy, _sy, _ct, _st;
    private int _width, _height;
    private WriteableBitmap? _bitmap;
    private int[] _pixels = [];
    private readonly List<(Vector2 At, Vector3 World, int Observations)> _targets = [];

    public MapView()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyPalette();
        ActualThemeChanged += (_, _) => ApplyPalette();
    }

    private void ApplyPalette()
    {
        _colors = ActualTheme == ElementTheme.Dark ? Dark : Light;
        MapSurface.Background = BrushFor(_colors.Surface);
        LowBand.Background = BrushFor(_colors.Low);
        MidBand.Background = BrushFor(_colors.Medium);
        HighBand.Background = BrushFor(_colors.High);
        UpdateLegend();
        Schedule();

        static SolidColorBrush BrushFor(int rgb) => new(Windows.UI.Color.FromArgb(
            255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }

    private void UpdateLegend()
    {
        if (_data == null) return;
        string highColor = _colors == Dark ? "Gold" : "Orange";
        Legend.Text = $"Observations per point    Blue  ≤2 ({_counts.Low:N0})     Teal  3–5 ({_counts.Medium:N0})     {highColor}  6+ ({_counts.High:N0})";
    }

    internal void Show(MapGeometry? map)
    {
        if (_pointer.HasValue)
        {
            _pointer = null;
            Area.ReleasePointerCaptures();
        }
        _selection = null;
        _targets.Clear();
        _data = map;
        Caption.Text = "";
        if (map == null || map.Points.Length == 0)
        {
            _data = null;
            Visibility = Visibility.Collapsed;
            Plane.Source = null;
            _bitmap = null;
            _pixels = [];
            Stats.Text = Legend.Text = "";
            return;
        }

        int n = map.Points.Length;
        int low = map.Points.Count(p => p.Observations <= 2);
        int high = map.Points.Count(p => p.Observations >= 6);
        int mid = n - low - high;
        Stats.Text = $"{n:N0} landmarks   ·   {map.Cameras.Length:N0} keyframes";
        _counts = (low, mid, high);
        UpdateLegend();
        int[] counts = [low, mid, high];
        for (int i = 0; i < counts.Length; i++)
            Bands.ColumnDefinitions[i].Width = new GridLength(counts[i], GridUnitType.Star);
        Frames.IsEnabled = map.Cameras.Length > 0;
        if (!Frames.IsEnabled) Frames.IsChecked = false;

        // Compute robust bounds once per snapshot. A few distant features can
        // otherwise reduce the main cluster to a tiny group of pixels.
        var pts = map.Points.Select(p => new Vector3(p.X, p.Y, p.Z)).ToArray();
        _center = new(Median(pts.Select(x => x.X)), Median(pts.Select(x => x.Y)), Median(pts.Select(x => x.Z)));
        var radii = pts.Select(p => Vector3.Distance(p, _center)).Order().ToArray();
        _range = Math.Clamp(radii[(int)((radii.Length - 1) * .96)], .25f, 100f);
        Visibility = Visibility.Visible;
        ResetView();

        static float Median(IEnumerable<float> x) { var v = x.Order().ToArray(); return v[v.Length / 2]; }
    }

    private void Reset(object sender, RoutedEventArgs e) => ResetView();
    private void Top(object sender, RoutedEventArgs e) { _tilt = MathF.PI / 2; _yaw = 0; Schedule(); }
    private void ChangeFrames(object sender, RoutedEventArgs e) => Schedule();

    private void ResetView()
    {
        _dx = _dy = 0;
        _zoom = 1;
        _tilt = .52f;
        _yaw = -.53f;
        Schedule();
    }

    private void InspectPoint(Point click)
    {
        var mouse = new Vector2((float)click.X, (float)click.Y);
        _selection = null;
        float closest = 11;
        foreach (var p in _targets)
        {
            float distance = Vector2.Distance(p.At,mouse);
            if (distance >= closest) continue;
            _selection = (p.World,p.Observations);
            closest = distance;
        }
        Schedule();
    }

    private void AreaResized(object sender, SizeChangedEventArgs e) => Schedule();
    private void BeginDrag(object sender, PointerRoutedEventArgs e)
    {
        if (_pointer.HasValue) return;
        var p = e.GetCurrentPoint(Area);
        _pointer = p.PointerId;
        _last = _start = p.Position;
        _dragged = false;
        _pan = p.Properties.IsRightButtonPressed || p.Properties.IsMiddleButtonPressed;
        Area.CapturePointer(e.Pointer);
        e.Handled = true;
    }
    private void Drag(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _pointer) return;
        var p = e.GetCurrentPoint(Area).Position;
        if (!_dragged && Math.Abs(p.X-_start.X)+Math.Abs(p.Y-_start.Y) < 3) return;
        _dragged = true;
        float x=(float)(p.X-_last.X), y=(float)(p.Y-_last.Y);
        if (_pan) { _dx+=x; _dy+=y; }
        else { _yaw+=x*.009f; _tilt=Math.Clamp(_tilt+y*.008f,-1.56f,MathF.PI/2); }
        _last = p;
        Schedule();
    }
    private void CancelDrag(object sender, PointerRoutedEventArgs e) { if (e.Pointer.PointerId == _pointer) _pointer = null; }
    private void EndDrag(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _pointer) return;
        _pointer = null;
        Area.ReleasePointerCapture(e.Pointer);
        if (!_dragged && !_pan) InspectPoint(e.GetCurrentPoint(Area).Position);
    }
    private void Wheel(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Area);
        var ratio = Math.Clamp(_zoom * MathF.Pow(1.14f,p.Properties.MouseWheelDelta/120f), .12f, 24f)/_zoom;
        _dx = (float)(p.Position.X-_width*.5) * (1-ratio) + _dx*ratio;
        _dy = (float)(p.Position.Y-_height*.5) * (1-ratio) + _dy*ratio;
        _zoom*=ratio;
        Schedule();
        e.Handled = true;
    }
    private void Keys(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Left:_yaw-=.12f;break;
            case VirtualKey.Right:_yaw+=.12f;break;
            case VirtualKey.Up:_tilt=Math.Min(MathF.PI/2,_tilt+.1f);break;
            case VirtualKey.Down:_tilt=Math.Max(-1.56f,_tilt-.1f);break;
            case VirtualKey.Add:case (VirtualKey)187:_zoom=Math.Min(24,_zoom*1.15f);break;
            case VirtualKey.Subtract:case (VirtualKey)189:_zoom=Math.Max(.12f,_zoom/1.15f);break;
            case VirtualKey.Home:ResetView();break;
            default:return;
        }
        Schedule();
        e.Handled = true;
    }

    // Coalesce input and layout notifications into one redraw.
    private void Schedule()
    {
        if (_queued || _data == null) return;
        _queued = true;
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _queued = false;
            if (_data is { } snapshot && IsLoaded && Area.ActualWidth >= 1 && Area.ActualHeight >= 1)
                Render(snapshot);
        })) _queued = false;
    }
    private Vector2 Screen(Vector3 v)
    {
        var p = v-_center;
        float x = p.X*_cy + p.Z*_sy, z = p.Z*_cy - p.X*_sy;
        return new(_width*.5f + _dx + _scale*x, _height*.5f + _dy + _scale*(z*_st-p.Y*_ct));
    }
    private void Pixel(int x, int y, int color)
    {
        if ((uint)x<(uint)_width && (uint)y<(uint)_height)
            _pixels[y*_width+x] = unchecked((int)0xFF000000) | color;
    }
    private void Line(Vector2 a, Vector2 b, int c)
    {
        float n=Math.Max(1, Math.Min(3200,(int)MathF.Ceiling(Vector2.Distance(a,b))));
        for (int i=0;i<=n;i++)
        {
            var p=Vector2.Lerp(a,b,i/n);
            Pixel((int)p.X,(int)p.Y,c);
        }
    }
    private void Dot(Vector2 p, int c, int r, bool ring=false)
    {
        if (p.X< -r || p.X>_width+r || p.Y< -r || p.Y>_height+r) return;
        int x=(int)MathF.Round(p.X), y=(int)MathF.Round(p.Y);
        for(int j=-r;j<=r;j++)
        for(int i=-r;i<=r;i++)
        {
            int d=i*i+j*j;
            if(d<=r*r+1 && (!ring || d>=(r-1)*(r-1))) Pixel(x+i,y+j,c);
        }
    }
    private void Render(MapGeometry map)
    {
        int w=(int)Math.Clamp(Area.ActualWidth,1,1800), h=(int)Math.Clamp(Area.ActualHeight,1,920);
        if (_bitmap==null || _width!=w || _height!=h)
        {
            _width=w; _height=h;
            _bitmap=new WriteableBitmap(w,h);
            _pixels=new int[w*h];
            Plane.Source=_bitmap;
        }
        // Empty pixels reveal the theme-aware surface behind the image.
        Array.Clear(_pixels);
        _targets.Clear();
        (_sy,_cy)=MathF.SinCos(_yaw);
        (_st,_ct)=MathF.SinCos(_tilt);
        _scale = Math.Min(w,h)*.48f*_zoom/_range;
        float spacing = MathF.Pow(10,MathF.Floor(MathF.Log10(40/_scale)));
        if (spacing*_scale < 18) spacing*=2;
        if (spacing*_scale < 15) spacing*=2.5f;
        int k=Math.Clamp((int)(w/(_scale*spacing))+3,8,75);
        float cx=MathF.Round(_center.X/spacing)*spacing,cz=MathF.Round(_center.Z/spacing)*spacing;
        float y=_center.Y - _range*.36f;
        for(int i=-k;i<=k;i++)
        {
            int c=i%5==0 ? _colors.MajorGrid : _colors.MinorGrid;
            Line(Screen(new(cx+i*spacing,y,cz-k*spacing)),Screen(new(cx+i*spacing,y,cz+k*spacing)),c);
            Line(Screen(new(cx-k*spacing,y,cz+i*spacing)),Screen(new(cx+k*spacing,y,cz+i*spacing)),c);
        }
        int stride = Math.Max(1, (map.Points.Length + 39999) / 40000);
        for (int i = 0; i < map.Points.Length; i += stride)
        {
            var p = map.Points[i];
            var v = new Vector3(p.X, p.Y, p.Z);
            var pos = Screen(v);
            if (pos.X < 0 || pos.Y < 0 || pos.X >= w || pos.Y >= h) continue;
            int color = p.Observations switch { <= 2 => _colors.Low, < 6 => _colors.Medium, _ => _colors.High };
            Dot(pos, color, map.Points.Length > 4000 || p.Observations <= 2 ? 1 : 2);
            _targets.Add((pos, v, p.Observations));
        }
        if (Frames.IsChecked == true)
            foreach (var f in map.Cameras) Dot(Screen(new(f.X, f.Y, f.Z)), _colors.Keyframe, 4, true);
        if (_selection is { } picked)
        {
            var at = Screen(picked.World);
            Dot(at, _colors.Surface, 8, true);
            Dot(at, _colors.Selection, 7, true);
            Caption.Text = picked.Observations == 1 ? "Selected landmark   ·   1 observation" :
                $"Selected landmark   ·   {picked.Observations:N0} observations";
        }
        else
        {
            Caption.Text = $"Grid {spacing:0.###} m   ·   " + (map.GravityAligned ? "Gravity aligned" : "Map axes");
        }
        if (Frames.IsChecked == true) Caption.Text += "   ·   Rings = keyframes";
        if (stride > 1) Caption.Text += "   ·   Sampled view";
        using (var stream = _bitmap.PixelBuffer.AsStream()) stream.Write(MemoryMarshal.AsBytes(_pixels.AsSpan()));
        _bitmap.Invalidate();
    }
}
