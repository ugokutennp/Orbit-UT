using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Orbit.Core;
using System.Diagnostics;
using System.Numerics;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;
using Windows.UI;

namespace Orbit;

public sealed partial class LiveView : UserControl
{
    private const float Fov = .73f;
    // Labels and projected rings share a hue. Light surfaces need darker inks
    // under the inverse (white) WinUI label foreground.
    private static readonly Vector4[] DarkColors =
    [
        new(1,.82f,.31f,1),new(.31f,.90f,.82f,1),new(.55f,.77f,1,1),
        new(1,.57f,.42f,1),new(.81f,.69f,1,1)
    ];
    private static readonly Vector4[] LightColors =
    [
        new(.52f,.34f,0,1),new(0,.42f,.37f,1),new(.09f,.35f,.62f,1),
        new(.67f,.24f,.12f,1),new(.45f,.27f,.72f,1)
    ];
    private Vector4[] _colors=DarkColors;
    private static readonly Quaternion LocalModelTurn = new(1,0,0,0);
    private readonly Vector3[] _positions = new Vector3[5];
    private readonly Quaternion[] _orientations = new Quaternion[5];
    private readonly Border[] _tags = new Border[5];
    private readonly TranslateTransform[] _moves = new TranslateTransform[5];
    private readonly DispatcherQueueTimer _idle;
    private Func<PositionFrame?>? _sample;
    private SceneRenderer? _renderer;
    private CancellationTokenSource? _lifetime;
    private Func<TrackerSnapshot?>? _state;
    private Func<bool>? _paused;
    private bool _demo, _rendering, _manual, _pan, _force = true;
    private int _visible, _session, _fps, _presented;
    private long _measure;
    private double _next;
    private string _reason = "";
    private float _yaw, _elevation, _distance, _framedDistance, _referenceY;
    private LiveFloor _floor;
    private Vector3 _center;
    private uint? _pointer;
    private Point _last;

    public LiveView()
    {
        InitializeComponent();
        _idle=DispatcherQueue.CreateTimer();
        _idle.Interval=TimeSpan.FromMilliseconds(250);
        _idle.IsRepeating=true;
        _idle.Tick+=(_,_)=>Tick();
        Surface.CompositionScaleChanged+=(_,_)=>_force=true;
        var labelStyle=(Style)Resources["LiveTrackerLabel"];
        for(int i=0;i<5;i++)
        {
            var b=new Border
            {
                Visibility=Visibility.Collapsed,
                Background=new SolidColorBrush(),
                CornerRadius=new CornerRadius(5), Width=78,Height=23,
                Child=new TextBlock { Text=$"Tracker {i+1}", Style=labelStyle },
                RenderTransform=_moves[i]=new TranslateTransform()
            };
            Labels.Children.Add(_tags[i]=b);
        }
        ActualThemeChanged+=(_,_)=>ApplyPalette();
        Unloaded+=(_,_)=>Stop();
    }

    private void ApplyPalette()
    {
        _colors=ActualTheme==ElementTheme.Light ? LightColors : DarkColors;
        for (int i=0;i<_tags.Length;i++)
        {
            var c=_colors[i];
            ((SolidColorBrush)_tags[i].Background).Color=Color.FromArgb(255,(byte)(c.X*255),(byte)(c.Y*255),(byte)(c.Z*255));
        }
        _force=true;
        if (!_rendering && _renderer!=null) Tick();
    }

    internal async void Start(bool demo, Func<TrackerSnapshot?> state, Func<bool> paused, Func<PositionFrame?> sample)
    {
        if (_lifetime!=null) return;
        var life=_lifetime=new CancellationTokenSource();
        _state=state;
        _sample=sample;
        _paused=paused;
        _demo=demo;
        ApplyPalette();
        _manual=false;
        _visible=_session=_fps=0;
        Empty.Visibility=Visibility.Visible;
        Empty.Text="Loading tracker model…";
        Counter.Text="Starting…";
        GridInfo.Visibility=Visibility.Collapsed;
        LiveNote.Text="Preparing live view";
        try
        {
            var token=life.Token;
            var renderer=await Task.Run(()=>SceneRenderer.CreateAsync(token),token);
            if (_lifetime!=life) { renderer.Dispose(); return; }
            _renderer=renderer;
            _idle.Start();
            Tick();
        }
        catch (OperationCanceledException) when (_lifetime!=life) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_lifetime==life) Fail(ex);
        }
    }

    internal void Stop()
    {
        var life=_lifetime;
        if (life==null) return;
        _lifetime=null;
        life.Cancel();
        life.Dispose();
        _idle.Stop();
        if (_rendering) CompositionTarget.Rendering-=OnRender;
        _rendering=false;
        _sample=null;
        _renderer?.Dispose();
        _renderer=null;
        _state=null;
        _paused=null;
        SetFloorButton.IsEnabled=false;
        _pointer=null;
        foreach (var b in _tags) b.Visibility=Visibility.Collapsed;
    }

    private void Fail(Exception error)
    {
        Stop();
        GridInfo.Visibility=Visibility.Collapsed;
        Counter.Text="3D unavailable";
        Empty.Text="Could not start Direct3D. Reopen Live to try again.";
        Empty.Visibility=Visibility.Visible;
        LiveNote.Text=$"Renderer error 0x{error.HResult:X8}";
    }

    private void RunFrames(bool enabled)
    {
        if (_rendering==enabled) return;
        _rendering=enabled;
        if(enabled)
        {
            _idle.Stop();
            _measure=Stopwatch.GetTimestamp();
            _presented=_fps=0;
            _next=0;
            CompositionTarget.Rendering+=OnRender;
        }
        else
        {
            CompositionTarget.Rendering-=OnRender;
            _idle.Start();
        }
    }

    private void OnRender(object? sender, object args)
    {
        // Frame pacing follows the display and never busy-waits on the UI thread.
        double now=Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
        if(now+.002<_next) return;
        _next=_next==0 || now-_next>.033 ? now+1d/60 : _next+1d/60;
        Tick();
    }

    private void ReadPositions()
    {
        int previous=_visible;
        _visible=0;
        if (_demo)
        {
            _visible=3;
            // Static reference poses, with a slow turn to preview orientation updates.
            float t=(Environment.TickCount64%360000)/1000f;
            _positions[0]=new(-.23f,.89f,.04f);
            _positions[1]=new(.22f,.95f,-.05f);
            _orientations[0]=Quaternion.CreateFromYawPitchRoll(-.28f+.32f*MathF.Sin(t),.64f,.16f)*LocalModelTurn;
            _orientations[1]=Quaternion.CreateFromYawPitchRoll(.8f,.25f+.24f*MathF.Sin(t*1.3f),-.3f)*LocalModelTurn;
        }
        else
        {
            var state=_state?.Invoke();
            bool paused=_paused?.Invoke()==true;
            if (paused || state?.ServerRunning!=true || !state.Trackers.Any(t=>t.Connected))
            {
                _reason=paused ? "Tracking setup is in progress." :
                    state?.ServerRunning==true ? "Turn on a paired tracker to see its position." : "Start the tracker server in Trackers.";
            }
            else if (_sample?.Invoke() is { } sample)
            {
                if(_session!=sample.Session) { _session=sample.Session;_manual=false; previous=0;_force=true; }
                _reason=sample.Poses.Length==0?sample.Note:"Waiting for verified tracking…";
                foreach(var pose in sample.Poses)
                {
                    for(int i=0; i<state.Trackers.Count; i++)
                    {
                        var device=state.Trackers[i];
                        int k=device.DisplayIndex;
                        if((uint)k>=5 || !device.Connected || device.Tracking==false ||
                            !string.Equals(device.Serial,pose.Serial,StringComparison.OrdinalIgnoreCase)) continue;
                        _positions[k]=pose.Position;
                        _orientations[k]=pose.Orientation;
                        _visible|=1<<k;
                        break;
                    }
                }
            }
        }
        if (_visible!=previous)
        {
            if (previous==0 || !_manual) Reset();
            _force=true;
        }
        else if (_distance<=0) Reset();
    }

    internal event Action? FloorChanged;
    internal float? FloorHeight => _floor.TrackerNumber==0 ? null : _floor.GridHeight(0);
    internal bool ObserveServer(TrackerSnapshot? snapshot)
    {
        if (!_floor.ObserveServer(snapshot)) return false;
        _force=true;
        return true;
    }

    internal void ClearFloor()
    {
        _floor.Clear();
        _force=true;
        FloorChanged?.Invoke();
    }

    private void SetFloor(object sender, RoutedEventArgs e) => Tick(captureFloor:true);

    private void Tick(bool captureFloor=false)
    {
        if(_renderer==null || _lifetime==null) return;
        try
        {
            bool wasLive=_visible!=0;
            ReadPositions();
            bool live=_visible!=0;
            if (live!=wasLive) SetFloorButton.IsEnabled=live;
            if (captureFloor && _floor.TryCapture(_positions,_visible))
            {
                _force=true;
                FloorChanged?.Invoke();
            }
            RunFrames(live);
            if (!live && !_force && Empty.Text==_reason) return;
            if (Surface.ActualWidth<2 || Surface.ActualHeight<2) return;
            _renderer.Resize(Surface);
            if (!live)
            {
                foreach(var b in _tags) b.Visibility=Visibility.Collapsed;
                Empty.Text=_reason;
                Empty.Visibility=Visibility.Visible;
                Counter.Text="Waiting for tracking";
                LiveNote.Text="No valid positions";
                GridInfo.Visibility=Visibility.Collapsed;
            }
            else if (_force)
            {
                Empty.Visibility=Visibility.Collapsed;
                GridInfo.Visibility=Visibility.Visible;
                LiveNote.Text=_renderer.HasModel ? (_demo?"Simulated poses · HTC model":"VIVE Ultimate Tracker") :
                    "HTC model unavailable · Showing positions only";
            }
            RenderFrame();
        }
        catch(Exception ex) when (ex is not OutOfMemoryException) { Fail(ex); }
    }

    private void Reset()
    {
        _center=Vector3.Zero;
        float minY=float.MaxValue;
        int n=0;
        for(int i=0;i<5;i++) if((_visible&(1<<i))!=0)
        {
            _center+=_positions[i];n++;
            minY=Math.Min(minY,_positions[i].Y);
        }
        if(n!=0) _center/=n;
        float radius=0;
        for(int i=0;i<5;i++) if((_visible&(1<<i))!=0)
            radius=MathF.Max(radius,Vector3.Distance(_center,_positions[i]));
        // Reframing only moves the automatic grid. A captured floor stays fixed.
        _referenceY=n==0 ? -.2f : minY-Math.Clamp(radius*.4f,.115f,.26f);
        _distance=_framedDistance=Math.Clamp(.55f+radius*3.1f,.55f,100f);
        _yaw=.32f;
        _elevation=.51f;
        _force=true;
        _manual=false;
    }

    private void RenderFrame()
    {
        float width=(float)Surface.ActualWidth,height=(float)Surface.ActualHeight;
        var eye=_center+Forward()*_distance;
        var camera=Matrix4x4.CreateLookAt(eye,_center,Vector3.UnitY)*
            Matrix4x4.CreatePerspectiveFieldOfView(Fov,width/height,.005f,300);
        // Keep the origin fixed while moving. Only pull back when a tracker
        // approaches the edge. Dragging or zooming gives the user full control.
        if (!_manual && _visible!=0 && width>=128 && height>=96)
        {
            float extra=0;
            for (int i=0;i<5;i++) if ((_visible&(1<<i))!=0)
            {
                var projected=Vector4.Transform(new Vector4(_positions[i],1), camera);
                float required=MathF.Max(MathF.Abs(projected.X)/.78f,MathF.Abs(projected.Y)/.66f);
                extra=Math.Max(extra,required-projected.W);
            }
            if (extra>.001f)
            {
                _distance=Math.Min(100,_distance+extra+.05f);
                eye=_center+Forward()*_distance;
                camera=Matrix4x4.CreateLookAt(eye,_center,Vector3.UnitY)*
                    Matrix4x4.CreatePerspectiveFieldOfView(Fov,width/height,.005f,300);
                _force=true;
            }
        }
        float step=_distance switch {<.4f=>.05f,<1.5f=>.1f,<3f=>.25f,<7=>.5f,_=>1};
        int count=0, inFrame=0;
        Span<Vector2> occupied=stackalloc Vector2[5];
        for(int k=0;k<5;k++)
        {
            var label=_tags[k];
            if ((_visible&(1<<k))==0) { label.Visibility=Visibility.Collapsed; continue; }
            var p=_positions[k];
            var rotation=Quaternion.Multiply(_orientations[k],LocalModelTurn);
            // Both the HTC mesh and the tracking coordinates are in metres.
            var matrix=Matrix4x4.CreateFromQuaternion(rotation);
            matrix.Translation=p;
            _renderer!.Instance(count++,matrix,_colors[k]);
            Vector4 clip=Vector4.Transform(new Vector4(p,1),camera);
            if(clip.W<=.005f || Math.Abs(clip.X)>clip.W || Math.Abs(clip.Y)>clip.W)
            { label.Visibility=Visibility.Collapsed;continue; }
            float radius=SceneRenderer.MarkerRadius*height/(2*clip.W*MathF.Tan(Fov/2));
            float x=(.5f+.5f*clip.X/clip.W)*width;
            float y=(.5f-.5f*clip.Y/clip.W)*height;
            var corner=new Vector2(Math.Clamp(x-39,5,Math.Max(5,width-83)),Math.Max(5,y-radius-32));
            for(int j=0;j<inFrame;j++)
                if(Math.Abs(occupied[j].X-corner.X)<80 && Math.Abs(occupied[j].Y-corner.Y)<25)
                    corner.Y=occupied[j].Y>32 ? occupied[j].Y-26 : Math.Min(height-26,y+radius+6);
            occupied[inFrame++]=corner;
            if(label.Visibility!=Visibility.Visible) label.Visibility=Visibility.Visible;
            _moves[k].X=corner.X;
            _moves[k].Y=corner.Y;
        }
        bool presented=_renderer!.Draw(camera,eye,_floor.GridHeight(_referenceY),step,count,ActualTheme==ElementTheme.Light);
        if(!presented) return;
        _presented++;
        var elapsed=Stopwatch.GetElapsedTime(_measure).TotalSeconds;
        if(count!=0 && (_force || elapsed>=1))
        {
            if(elapsed>=1)
            {
                _fps=(int)Math.Round(_presented/elapsed);
                _measure=Stopwatch.GetTimestamp();
                _presented=0;
            }
            string title=_demo ? "Demo" : "Live";
            Counter.Text=$"{title}   ·   {count} tracked"+(_fps>0 ? $"   ·   {_fps} fps" : "");
            string grid=_floor.TrackerNumber==0 ? "Reference grid" : $"Floor set from Tracker {_floor.TrackerNumber}";
            GridText.Text=$"{grid}   ·   {step:0.##} m spacing"+(inFrame<count?"   ·   Off screen — Fit all":"");
        }
        _force=false;
    }

    private Vector3 Forward() => new(MathF.Sin(_yaw)*MathF.Cos(_elevation), MathF.Sin(_elevation),
        MathF.Cos(_yaw)*MathF.Cos(_elevation));
    private void SurfaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // A transient narrow panel during layout must not permanently pull the camera back.
        // Recompute automatic framing from the original fit without moving the origin.
        if (!_manual && _framedDistance>0) _distance=_framedDistance;
        _force=true;
    }
    private void Top(object sender, RoutedEventArgs e) { _yaw=0;_elevation=MathF.PI/2-.001f; _manual=_force=true; }
    private void Fit(object sender, RoutedEventArgs e) => Reset();
    private void StartDrag(object sender,PointerRoutedEventArgs e)
    {
        if(_pointer.HasValue) return;
        var p=e.GetCurrentPoint(Area);
        _last=p.Position;
        _pointer=p.PointerId;
        _pan=p.Properties.IsRightButtonPressed || p.Properties.IsMiddleButtonPressed;
        Area.CapturePointer(e.Pointer);
        e.Handled=true;
    }
    private void EndDrag(object sender,PointerRoutedEventArgs e)
    {
        if(_pointer!=e.Pointer.PointerId)return;
        _pointer=null;
        Area.ReleasePointerCapture(e.Pointer);
    }
    private void CaptureLost(object sender,PointerRoutedEventArgs e)
    {
        if (_pointer==e.Pointer.PointerId) _pointer=null;
    }
    private void Drag(object sender,PointerRoutedEventArgs e)
    {
        if(_pointer!=e.Pointer.PointerId)return;
        var p=e.GetCurrentPoint(Area).Position;
        float dx=(float)(p.X-_last.X),dy=(float)(p.Y-_last.Y);
        _last=p;
        if(_pan)
        {
            var f=Forward();
            var right=Vector3.Normalize(Vector3.Cross(Vector3.UnitY,f));
            var up=Vector3.Cross(f,right);
            _center+=(up*dy-right*dx)*(2*_distance*MathF.Tan(Fov/2)/(float)Math.Max(1,Area.ActualHeight));
        }
        else { _yaw-=dx*.008f;_elevation=Math.Clamp(_elevation+dy*.008f,-1.55f,1.5698f); }
        _manual=_force=true;
    }
    private void Zoom(object sender,PointerRoutedEventArgs e)
    {
        float delta=e.GetCurrentPoint(Area).Properties.MouseWheelDelta/120f;
        _distance=Math.Clamp(_distance*MathF.Pow(.875f,delta),.105f,100);
        _manual=_force=true;
        e.Handled=true;
    }
    private void Keys(object sender,KeyRoutedEventArgs e)
    {
        switch(e.Key)
        {
            case VirtualKey.Left:_yaw-=.1f;break;
            case VirtualKey.Right:_yaw+=.1f;break;
            case VirtualKey.Up:_elevation=Math.Min(1.5698f,_elevation+.1f);break;
            case VirtualKey.Down:_elevation=Math.Max(-1.55f,_elevation-.1f);break;
            case VirtualKey.Add:case (VirtualKey)187:_distance=Math.Max(.105f,_distance*.85f);break;
            case VirtualKey.Subtract:case (VirtualKey)189:_distance=Math.Min(100,_distance*1.15f);break;
            case VirtualKey.Home:Reset();e.Handled=true;return;
            default:return;
        }
        _manual=_force=true;
        e.Handled=true;
    }
}
