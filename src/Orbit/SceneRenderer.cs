using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Orbit.Core;
using Windows.Graphics.Imaging;

namespace Orbit;

// A scene owns a D3D device only for the lifetime of the visible Live page.
// Load on a worker, then attach, render and destroy on the XAML thread.
internal sealed class SceneRenderer : IDisposable
{
    internal const float MarkerRadius = .049f; // metres, used for labels and grid rings
    private const string Dll = "Orbit.Scene.dll";
    [DllImport(Dll, ExactSpelling = true)] private static extern int SceneCreate(out nint scene);
    [DllImport(Dll, ExactSpelling = true)] private static extern int SceneMesh(nint scene, [In] TrackerVertex[] vertices,
        uint length, [In] byte[] albedo, [In] byte[] specular, uint side);
    [DllImport(Dll, ExactSpelling = true)] private static extern int SceneSize(nint scene,nint panel,uint w,uint h,float scale);
    [DllImport(Dll, ExactSpelling = true)] private static extern int SceneDraw(nint scene,[In] float[] frame,uint n);
    [DllImport(Dll, ExactSpelling = true)] private static extern void SceneDestroy(nint scene);

    // HLSL layout: VP, inverse VP, 5 world matrices, eye, grid parameters, 5 colors.
    private readonly float[] _buffer = new float[140];
    private nint _scene;
    private uint _width, _height;
    private float _scale;
    internal bool HasModel { get; private set; }

    internal static async Task<SceneRenderer> CreateAsync(CancellationToken token)
    {
        var renderer=new SceneRenderer();
        try
        {
            token.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(SceneCreate(out renderer._scene));
            string? path=TrackerRuntime.TrackerModel();
            if (path == null) return renderer;
            try
            {
                var vertices=TrackerMesh.Load(path);
                var root=Path.Combine(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path));
                token.ThrowIfCancellationRequested();
                var diffuse=await Texture(root+"_BaseColor.png");
                token.ThrowIfCancellationRequested();
                byte[] specular;
                try { specular=await Texture(root+"_Specular.png"); }
                catch (Exception e) when (e is IOException or InvalidDataException or COMException)
                { specular=new byte[diffuse.Length]; }
                token.ThrowIfCancellationRequested();
                if (Marshal.SizeOf<TrackerVertex>() != 32) throw new InvalidDataException();
                Marshal.ThrowExceptionForHR(SceneMesh(renderer._scene,vertices,(uint)vertices.Length,diffuse,specular,1024));
                renderer.HasModel=true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or InvalidDataException)
            { /* Retain the tracking grid and numbered positions if assets are unavailable. */ }
            return renderer;
        }
        catch { renderer.Dispose(); throw; }
    }

    private static async Task<byte[]> Texture(string path)
    {
        using var file=File.OpenRead(path);
        if(file.Length is < 32 or > 16777216) throw new InvalidDataException();
        using var stream=file.AsRandomAccessStream();
        var decoder=await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId,stream);
        if(decoder.PixelHeight!=1024 || decoder.PixelWidth!=1024) throw new InvalidDataException();
        var pixels=await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,
            new BitmapTransform(),ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage);
        var data=pixels.DetachPixelData();
        if(data.Length!=1024*1024*4) throw new InvalidDataException();
        return data;
    }

    internal void Resize(SwapChainPanel panel)
    {
        // Bound allocation even on high-DPI displays. Use logical sizes for input and labels.
        var scale=(float)Math.Min(panel.CompositionScaleX,Math.Min(2560/Math.Max(1,panel.ActualWidth),1600/Math.Max(1,panel.ActualHeight)));
        if (scale<=0) return;
        uint w=(uint)Math.Max(1,Math.Round(panel.ActualWidth*scale)),h=(uint)Math.Max(1,Math.Round(panel.ActualHeight*scale));
        if(_width==w && _height==h && _scale==scale) return;
        var source=((WinRT.IWinRTObject)panel).NativeObject;
        Marshal.ThrowExceptionForHR(SceneSize(_scene,source.ThisPtr,w,h,scale));
        GC.KeepAlive(source);
        _width=w; _height=h; _scale=scale;
    }

    internal void Instance(int index,Matrix4x4 matrix,Vector4 color)
    {
        MemoryMarshal.Cast<float, Matrix4x4>(_buffer.AsSpan())[2+index]=matrix;
        MemoryMarshal.Cast<float, Vector4>(_buffer.AsSpan())[30+index]=color;
    }

    internal bool Draw(in Matrix4x4 camera,Vector3 eye,float gridY,float step,int count,bool light)
    {
        if (_width==0 || !Matrix4x4.Invert(camera,out var inverse)) return false;
        Span<Matrix4x4> matrices=MemoryMarshal.Cast<float, Matrix4x4>(_buffer.AsSpan());
        matrices[0]=camera;
        matrices[1]=inverse;
        Span<Vector4> parameters=MemoryMarshal.Cast<float,Vector4>(_buffer.AsSpan());
        parameters[28]=new Vector4(eye,light ? 0f : 1f);
        parameters[29]=new Vector4(gridY,step,count,MarkerRadius);
        int result=SceneDraw(_scene,_buffer,(uint)count);
        Marshal.ThrowExceptionForHR(result);
        return result==0;
    }

    public void Dispose()
    {
        if (_scene!=0) { SceneDestroy(_scene); _scene=0; }
    }
}
