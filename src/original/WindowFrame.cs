using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace WuwaChest
{
    // 只采集指定窗口的独立画面。不采集显示器，不保留上一轮的帧。
    internal static class WindowFrame
    {
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        // PrintWindow 会等待目标处理消息。超时后让工作线程自行释放位图，不积压新的请求。
        static int printing;
        internal static Bitmap Print(IntPtr window,Size size,Func<bool> stop)
        {
            if(Interlocked.CompareExchange(ref printing,1,0)!=0)
                throw new TimeoutException("上次窗口绘制还未结束。");
            Task<Bitmap> job=Task.Run(delegate {
                Bitmap image=null;
                try
                {
                    image=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb);
                    using(Graphics g=Graphics.FromImage(image))
                    {
                        g.Clear(Color.Black);
                        IntPtr dc=g.GetHdc();
                        try
                        {
                            if(!PrintWindow(window,dc,2))throw new InvalidOperationException("桌宠未提供窗口画面。");
                        }
                        finally {g.ReleaseHdc(dc);}
                    }
                    return image;
                }
                catch {if(image!=null)image.Dispose();throw;}
                finally {Interlocked.Exchange(ref printing,0);}
            });
            var clock=Stopwatch.StartNew();
            while(!job.IsCompleted)
            {
                if(stop() || clock.ElapsedMilliseconds>=1200)
                {
                    job.ContinueWith(t=>{if(t.Status==TaskStatus.RanToCompletion)t.Result.Dispose();
                        else if(t.IsFaulted)GC.KeepAlive(t.Exception);});
                    throw new TimeoutException("等待窗口绘制超时。");
                }
                Thread.Sleep(10);
            }
            return job.GetAwaiter().GetResult();
        }
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IItemInterop
        {
            IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        }
        [ComImport,Guid("905A0FEF-BC53-11DF-8C49-001E4FC686DA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IBufferBytes { IntPtr Buffer(); }
        [DllImport("kernel32.dll",EntryPoint="RtlMoveMemory")]
        static extern void Copy(IntPtr target, IntPtr source, UIntPtr bytes);

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter,int driver,IntPtr software,uint flags,
            IntPtr levels,uint count,uint version,out IntPtr device,out int level,out IntPtr context);
        [DllImport("d3d11.dll")]
        static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi,out IntPtr device);

        static IDirect3DDevice CreateDevice()
        {
            IntPtr dev=IntPtr.Zero, context=IntPtr.Zero, dxgi=IntPtr.Zero, direct=IntPtr.Zero;
            try
            {
                int level;
                int hr=D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,32,IntPtr.Zero,0,7,out dev,out level,out context);
                if(hr<0) hr=D3D11CreateDevice(IntPtr.Zero,5,IntPtr.Zero,32,IntPtr.Zero,0,7,out dev,out level,out context);
                Marshal.ThrowExceptionForHR(hr);
                Guid iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dev,ref iid,out dxgi));
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out direct));
                return (IDirect3DDevice)Marshal.GetObjectForIUnknown(direct);
            }
            finally
            {
                if (direct!=IntPtr.Zero) Marshal.Release(direct);
                if (dxgi!=IntPtr.Zero) Marshal.Release(dxgi);
                if (context!=IntPtr.Zero) Marshal.Release(context);
                if (dev!=IntPtr.Zero) Marshal.Release(dev);
            }
        }

        static GraphicsCaptureItem Item(IntPtr window)
        {
            var factory=(IItemInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
            Guid id=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            IntPtr p=factory.CreateForWindow(window,ref id);
            try {return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(p);}
            finally {if(p!=IntPtr.Zero)Marshal.Release(p);}
        }

        internal static Bitmap Read(IntPtr window,Size expected,Func<bool> stop)
        {
            if(!GraphicsCaptureSession.IsSupported())throw new NotSupportedException("当前系统不支持窗口采集。");
            var item=Item(window);
            var size=item.Size;
            if(size.Width!=expected.Width || size.Height!=expected.Height)
                throw new InvalidOperationException("窗口画面和输入区域大小不一致。");
            using(var dev=CreateDevice())
            using(var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(dev,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,size))
            using(var session=pool.CreateCaptureSession(item))
            {
                if(Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent(
                    "Windows.Graphics.Capture.GraphicsCaptureSession","IsCursorCaptureEnabled"))
                    session.IsCursorCaptureEnabled=false;
                session.StartCapture();
                var timer=Stopwatch.StartNew();
                while(timer.ElapsedMilliseconds<1100 && !stop())
                {
                    using(var frame=pool.TryGetNextFrame())
                    {
                        if(frame==null){Thread.Sleep(16);continue;}
                        if(frame.ContentSize.Width!=size.Width || frame.ContentSize.Height!=size.Height)
                            throw new InvalidOperationException("采集期间桌宠尺寸发生了变化。");
                        var op=SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
                        while(op.Status==Windows.Foundation.AsyncStatus.Started)
                        {
                            if(stop()||timer.ElapsedMilliseconds>1600){op.Cancel();throw new TimeoutException("读取超时。");}
                            Thread.Sleep(4);
                        }
                        using(var data=op.GetResults())
                        {
                            uint length=checked((uint)(size.Width*size.Height*4));
                            var pixels=new Windows.Storage.Streams.Buffer(length);
                            data.CopyToBuffer(pixels);
                            if(pixels.Length!=length)throw new InvalidOperationException("画面不完整。");
                            Bitmap bitmap=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb);
                            try
                            {
                                var bits=bitmap.LockBits(new Rectangle(Point.Empty,expected),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                                try{Copy(bits.Scan0,((IBufferBytes)(object)pixels).Buffer(),(UIntPtr)length);GC.KeepAlive(pixels);}
                                finally{bitmap.UnlockBits(bits);}
                                return bitmap;
                            }
                            catch {bitmap.Dispose();throw;}
                        }
                    }
                }
                throw new TimeoutException("未收到新的窗口画面。");
            }
        }
    }
}
