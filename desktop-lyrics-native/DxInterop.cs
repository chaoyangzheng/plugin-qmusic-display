using System.Runtime.InteropServices;

namespace DesktopLyricsNative;

internal static unsafe class DxInterop
{
    // COM & DirectX GUIDs
    public static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    public static readonly Guid IID_IDXGIFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    public static readonly Guid IID_IDXGISurface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    public static readonly Guid IID_ID2D1Factory1 = new("bb12d362-daee-4b9a-aa1d-14ba401cfa1f");
    public static readonly Guid IID_IDWriteFactory = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
    public static readonly Guid CLSID_WICImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    public static readonly Guid IID_IWICImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    public static readonly Guid GUID_WICPixelFormat32bppPBGRA = new("6fddc324-4e03-4bfe-b185-3d77768dc910");
    public static readonly Guid CLSID_D2D1GaussianBlur = new("1feb6d69-2fe6-4ac9-8c58-1d7f93e7a6a5");
    public static readonly Guid CLSID_D2D1Shadow = new("c67ea361-1863-4e69-89db-695d3e9a5b6b");
    public static readonly Guid CLSID_FileOpenDialog = new("dc1c5a9c-e88a-4dde-a5a1-60f82a20aef7");
    public static readonly Guid IID_IFileOpenDialog = new("d57c7288-d4ad-4768-be02-9d969532d960");

    public const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    public const uint D3D_DRIVER_TYPE_HARDWARE = 1;
    public const uint D3D_DRIVER_TYPE_WARP = 5;
    public const uint D3D11_SDK_VERSION = 7;

    public const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    public const uint DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
    public const uint DXGI_SCALING_STRETCH = 0;
    public const uint DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL = 3;
    public const uint DXGI_ALPHA_MODE_PREMULTIPLIED = 1;

    public const uint D2D1_FACTORY_TYPE_SINGLE_THREADED = 0;
    public const uint D2D1_DEVICE_CONTEXT_OPTIONS_NONE = 0;
    public const uint D2D1_BITMAP_OPTIONS_TARGET = 0x00000001;
    public const uint D2D1_BITMAP_OPTIONS_CANNOT_DRAW = 0x00000002;
    public const uint D2D1_ALPHA_MODE_PREMULTIPLIED = 1;
    public const uint D2D1_EXTEND_MODE_CLAMP = 0;
    public const uint D2D1_GAMMA_2_2 = 0;
    public const uint D2D1_INTERPOLATION_MODE_LINEAR = 1;
    public const uint D2D1_INTERPOLATION_MODE_HIGH_QUALITY_CUBIC = 5;
    public const uint D2D1_GAUSSIANBLUR_PROP_STANDARD_DEVIATION = 0;
    public const uint D2D1_GAUSSIANBLUR_PROP_OPTIMIZATION = 1;
    public const uint D2D1_GAUSSIANBLUR_PROP_BORDER_MODE = 2;
    public const uint D2D1_BORDER_MODE_HARD = 1;
    public const uint D2D1_SHADOW_PROP_BLUR_STANDARD_DEVIATION = 0;
    public const uint D2D1_SHADOW_PROP_COLOR = 1;

    public const uint DWRITE_FACTORY_TYPE_SHARED = 0;
    public const uint DWRITE_FONT_WEIGHT_NORMAL = 400;
    public const uint DWRITE_FONT_WEIGHT_SEMI_BOLD = 600;
    public const uint DWRITE_FONT_WEIGHT_BOLD = 700;
    public const uint DWRITE_FONT_STYLE_NORMAL = 0;
    public const uint DWRITE_FONT_STRETCH_NORMAL = 5;
    public const uint DWRITE_TEXT_ALIGNMENT_LEADING = 0;
    public const uint DWRITE_TEXT_ALIGNMENT_CENTER = 2;
    public const uint DWRITE_PARAGRAPH_ALIGNMENT_NEAR = 0;
    public const uint DWRITE_PARAGRAPH_ALIGNMENT_CENTER = 2;
    public const uint DWRITE_WORD_WRAPPING_WRAP = 0;
    public const uint DWRITE_WORD_WRAPPING_NO_WRAP = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_COLOR_F
    {
        public float R, G, B, A;
        public D2D1_COLOR_F(float r, float g, float b, float a) { R = r; G = g; B = b; A = a; }
        public static D2D1_COLOR_F FromArgb(byte a, byte r, byte g, byte b)
            => new(r / 255f, g / 255f, b / 255f, a / 255f);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_POINT_2F
    {
        public float X, Y;
        public D2D1_POINT_2F(float x, float y) { X = x; Y = y; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_RECT_F
    {
        public float Left, Top, Right, Bottom;
        public D2D1_RECT_F(float l, float t, float r, float b) { Left = l; Top = t; Right = r; Bottom = b; }
        public static D2D1_RECT_F FromXYWH(float x, float y, float w, float h) => new(x, y, x + w, y + h);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_ROUNDED_RECT
    {
        public D2D1_RECT_F Rect;
        public float RadiusX, RadiusY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_MATRIX_3X2_F
    {
        public float M11, M12, M21, M22, M31, M32;
        public static D2D1_MATRIX_3X2_F Identity => new() { M11 = 1, M22 = 1 };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_GRADIENT_STOP
    {
        public float Position;
        public D2D1_COLOR_F Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES
    {
        public D2D1_POINT_2F StartPoint;
        public D2D1_POINT_2F EndPoint;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_BRUSH_PROPERTIES
    {
        public float Opacity;
        public D2D1_MATRIX_3X2_F Transform;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_PIXEL_FORMAT
    {
        public uint Format;
        public uint AlphaMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_BITMAP_PROPERTIES1
    {
        public D2D1_PIXEL_FORMAT PixelFormat;
        public float DpiX, DpiY;
        public uint BitmapOptions;
        public IntPtr ColorContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D2D1_LAYER_PARAMETERS1
    {
        public D2D1_RECT_F ContentBounds;
        public IntPtr GeometricMask;
        public uint MaskAntialiasMode;
        public D2D1_MATRIX_3X2_F MaskTransform;
        public float Opacity;
        public IntPtr OpacityBrush;
        public uint LayerOptions;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWRITE_TEXT_METRICS
    {
        public float Left, Top, Width, WidthIncludingTrailingWhitespace, Height, LayoutWidth, LayoutHeight;
        public uint MaxBidiReorderingDepth, LineCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWRITE_TEXT_RANGE
    {
        public uint StartPosition, Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_SAMPLE_DESC
    {
        public uint Count, Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_SWAP_CHAIN_DESC1
    {
        public uint Width, Height, Format;
        public int Stereo;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint BufferUsage, BufferCount, Scaling, SwapEffect, AlphaMode, Flags;
    }

    [DllImport("d3d11.dll")]
    public static extern int D3D11CreateDevice(
        IntPtr pAdapter, uint DriverType, IntPtr Software, uint Flags,
        IntPtr pFeatureLevels, uint FeatureLevels, uint SDKVersion,
        out IntPtr ppDevice, out uint pFeatureLevel, out IntPtr ppImmediateContext);

    [DllImport("d2d1.dll")]
    public static extern int D2D1CreateFactory(uint factoryType, ref Guid riid, IntPtr pFactoryOptions, out IntPtr ppIFactory);

    [DllImport("dwrite.dll")]
    public static extern int DWriteCreateFactory(uint factoryType, ref Guid iid, out IntPtr factory);

    [DllImport("dcomp.dll")]
    public static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr dcompositionDevice);

    [DllImport("ole32.dll")]
    public static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    public static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    public static IntPtr Slot(IntPtr obj, int index) => (*(IntPtr**)obj)[index];

    public static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(ptr, 2))(ptr);
            ptr = IntPtr.Zero;
        }
    }

    public static int QueryInterface(IntPtr obj, ref Guid iid, out IntPtr ppv)
    {
        fixed (Guid* pIid = &iid)
        fixed (IntPtr* pOut = &ppv)
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(obj, 0))(obj, pIid, pOut);
    }

    public static Guid IID_IDCompositionDevice => new("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
}
