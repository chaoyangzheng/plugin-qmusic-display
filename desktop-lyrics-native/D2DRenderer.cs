using System.Runtime.InteropServices;
using static DesktopLyricsNative.DxInterop;

namespace DesktopLyricsNative;

internal sealed unsafe class D2DRenderer : IDisposable
{
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _dxgiDevice;
    private IntPtr _swapChain;
    private IntPtr _dcompDevice;
    private IntPtr _dcompTarget;
    private IntPtr _dcompVisual;
    private IntPtr _d2dFactory;
    private IntPtr _d2dDevice;
    private IntPtr _d2dContext;
    private IntPtr _targetBitmap;
    private IntPtr _dwriteFactory;
    private IntPtr _wicFactory;
    private IntPtr _blurEffect;

    private int _width;
    private int _height;

    public bool IsInitialized => _d2dContext != IntPtr.Zero;
    public string LastError { get; private set; } = string.Empty;

    private bool Fail(string step, int hr)
    {
        LastError = $"{step} failed: hr=0x{hr:X8}";
        return false;
    }

    public bool Initialize(IntPtr hwnd, int width, int height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);

        CoInitializeEx(IntPtr.Zero, 2); // COINIT_APARTMENTTHREADED

        int hr = D3D11CreateDevice(
            IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, IntPtr.Zero, 0, D3D11_SDK_VERSION,
            out _d3dDevice, out _, out _d3dContext);
        if (hr < 0)
        {
            hr = D3D11CreateDevice(
                IntPtr.Zero, D3D_DRIVER_TYPE_WARP, IntPtr.Zero,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT, IntPtr.Zero, 0, D3D11_SDK_VERSION,
                out _d3dDevice, out _, out _d3dContext);
        }
        if (hr < 0) return Fail("D3D11CreateDevice", hr);

        var iidDxgiDev = IID_IDXGIDevice;
        hr = QueryInterface(_d3dDevice, ref iidDxgiDev, out _dxgiDevice);
        if (hr < 0) return Fail("QI(IDXGIDevice)", hr);

        IntPtr adapter = IntPtr.Zero;
        IntPtr dxgiFactory = IntPtr.Zero;
        try
        {
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(_dxgiDevice, 7))(_dxgiDevice, &adapter);
            if (hr < 0) return Fail("GetAdapter", hr);

            var iidFactory2 = IID_IDXGIFactory2;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(adapter, 6))(adapter, &iidFactory2, &dxgiFactory);
            if (hr < 0) return Fail("GetParent(IDXGIFactory2)", hr);

            var desc = new DXGI_SWAP_CHAIN_DESC1
            {
                Width = (uint)_width,
                Height = (uint)_height,
                Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount = 2,
                Scaling = DXGI_SCALING_STRETCH,
                SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
                AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED
            };

            fixed (IntPtr* pSwap = &_swapChain)
            {
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, DXGI_SWAP_CHAIN_DESC1*, IntPtr, IntPtr*, int>)
                    Slot(dxgiFactory, 24))(dxgiFactory, _dxgiDevice, &desc, IntPtr.Zero, pSwap);
            }
            if (hr < 0) return Fail("CreateSwapChainForComposition", hr);
        }
        finally
        {
            SafeRelease(ref dxgiFactory);
            SafeRelease(ref adapter);
        }

        var iidD2dFac = IID_ID2D1Factory1;
        hr = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, ref iidD2dFac, IntPtr.Zero, out _d2dFactory);
        if (hr < 0) return Fail("D2D1CreateFactory", hr);

        fixed (IntPtr* pDev = &_d2dDevice)
        {
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Slot(_d2dFactory, 17))(_d2dFactory, _dxgiDevice, pDev);
            if (hr < 0) return Fail("D2DFactory.CreateDevice", hr);
        }

        fixed (IntPtr* pCtx = &_d2dContext)
        {
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(_d2dDevice, 4))(_d2dDevice, D2D1_DEVICE_CONTEXT_OPTIONS_NONE, pCtx);
            if (hr < 0) return Fail("D2DDevice.CreateDeviceContext", hr);
        }

        var iidDcomp = IID_IDCompositionDevice;
        hr = DCompositionCreateDevice(_dxgiDevice, ref iidDcomp, out _dcompDevice);
        if (hr < 0) return Fail("DCompositionCreateDevice", hr);

        fixed (IntPtr* pTarget = &_dcompTarget)
        {
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)Slot(_dcompDevice, 6))(_dcompDevice, hwnd, 1, pTarget);
            if (hr < 0) return Fail("DComp.CreateTargetForHwnd", hr);
        }

        fixed (IntPtr* pVisual = &_dcompVisual)
        {
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(_dcompDevice, 7))(_dcompDevice, pVisual);
            if (hr < 0) return Fail("DComp.CreateVisual", hr);
        }

        // IDCompositionVisual::SetContent (slot 15), IDCompositionTarget::SetRoot (slot 3), Commit (slot 3)
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(_dcompVisual, 15))(_dcompVisual, _swapChain);
        if (hr < 0) return Fail("DCompVisual.SetContent", hr);
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(_dcompTarget, 3))(_dcompTarget, _dcompVisual);
        if (hr < 0) return Fail("DCompTarget.SetRoot", hr);
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(_dcompDevice, 3))(_dcompDevice);

        var iidDw = IID_IDWriteFactory;
        hr = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, ref iidDw, out _dwriteFactory);
        if (hr < 0) return Fail("DWriteCreateFactory", hr);

        var clsidWic = CLSID_WICImagingFactory;
        var iidWic = IID_IWICImagingFactory;
        CoCreateInstance(ref clsidWic, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, ref iidWic, out _wicFactory);

        var clsidBlur = CLSID_D2D1GaussianBlur;
        fixed (IntPtr* pBlur = &_blurEffect)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(_d2dContext, 63))(_d2dContext, &clsidBlur, pBlur);
        }

        return BindSwapChainTarget();
    }

    private bool BindSwapChainTarget()
    {
        SafeRelease(ref _targetBitmap);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(_d2dContext, 74))(_d2dContext, IntPtr.Zero);

        var iidSurf = IID_IDXGISurface;
        IntPtr surface = IntPtr.Zero;
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Slot(_swapChain, 9))(_swapChain, 0, &iidSurf, &surface);
            if (hr < 0) return false;

            var props = new D2D1_BITMAP_PROPERTIES1
            {
                PixelFormat = new D2D1_PIXEL_FORMAT { Format = DXGI_FORMAT_B8G8R8A8_UNORM, AlphaMode = D2D1_ALPHA_MODE_PREMULTIPLIED },
                DpiX = 96f,
                DpiY = 96f,
                BitmapOptions = D2D1_BITMAP_OPTIONS_TARGET | D2D1_BITMAP_OPTIONS_CANNOT_DRAW
            };

            fixed (IntPtr* pBmp = &_targetBitmap)
            {
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D2D1_BITMAP_PROPERTIES1*, IntPtr*, int>)
                    Slot(_d2dContext, 62))(_d2dContext, surface, &props, pBmp);
            }
            if (hr < 0) return false;

            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(_d2dContext, 74))(_d2dContext, _targetBitmap);
            return true;
        }
        finally
        {
            SafeRelease(ref surface);
        }
    }

    public void Resize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _width && height == _height) return;

        _width = width;
        _height = height;
        SafeRelease(ref _targetBitmap);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(_d2dContext, 74))(_d2dContext, IntPtr.Zero);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, uint, int>)Slot(_swapChain, 13))(
            _swapChain, 2, (uint)_width, (uint)_height, DXGI_FORMAT_B8G8R8A8_UNORM, 0);
        BindSwapChainTarget();
    }

    public void BeginDraw(D2D1_COLOR_F clearColor)
    {
        ((delegate* unmanaged[Stdcall]<IntPtr, void>)Slot(_d2dContext, 48))(_d2dContext);
        var id = D2D1_MATRIX_3X2_F.Identity;
        ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_MATRIX_3X2_F*, void>)Slot(_d2dContext, 30))(_d2dContext, &id);
        ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, void>)Slot(_d2dContext, 47))(_d2dContext, &clearColor);
    }

    public void EndDraw()
    {
        ulong t1, t2;
        ((delegate* unmanaged[Stdcall]<IntPtr, ulong*, ulong*, int>)Slot(_d2dContext, 49))(_d2dContext, &t1, &t2);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Slot(_swapChain, 8))(_swapChain, 1, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(_dcompDevice, 3))(_dcompDevice);
    }

    public IntPtr CreateSolidBrush(D2D1_COLOR_F color)
    {
        IntPtr brush = IntPtr.Zero;
        var props = new D2D1_BRUSH_PROPERTIES { Opacity = 1f, Transform = D2D1_MATRIX_3X2_F.Identity };
        ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, D2D1_BRUSH_PROPERTIES*, IntPtr*, int>)
            Slot(_d2dContext, 8))(_d2dContext, &color, &props, &brush);
        return brush;
    }

    public void FillRoundedRect(float x, float y, float w, float h, float r, D2D1_COLOR_F color)
    {
        IntPtr brush = CreateSolidBrush(color);
        if (brush == IntPtr.Zero) return;
        try
        {
            var rr = new D2D1_ROUNDED_RECT { Rect = D2D1_RECT_F.FromXYWH(x, y, w, h), RadiusX = r, RadiusY = r };
            ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_ROUNDED_RECT*, IntPtr, void>)Slot(_d2dContext, 19))(_d2dContext, &rr, brush);
        }
        finally
        {
            SafeRelease(ref brush);
        }
    }

    public void DrawRoundedRect(float x, float y, float w, float h, float r, float strokeWidth, D2D1_COLOR_F color)
    {
        IntPtr brush = CreateSolidBrush(color);
        if (brush == IntPtr.Zero) return;
        try
        {
            var rr = new D2D1_ROUNDED_RECT { Rect = D2D1_RECT_F.FromXYWH(x, y, w, h), RadiusX = r, RadiusY = r };
            ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_ROUNDED_RECT*, IntPtr, float, IntPtr, void>)
                Slot(_d2dContext, 18))(_d2dContext, &rr, brush, strokeWidth, IntPtr.Zero);
        }
        finally
        {
            SafeRelease(ref brush);
        }
    }

    public IntPtr CreateTextFormat(string fontName, float fontSize, bool bold, bool center = true)
    {
        IntPtr fmt = IntPtr.Zero;
        fixed (char* pFont = fontName)
        fixed (char* pLocale = "zh-cn")
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, uint, uint, uint, float, char*, IntPtr*, int>)
                Slot(_dwriteFactory, 15))(
                _dwriteFactory, pFont, IntPtr.Zero,
                bold ? DWRITE_FONT_WEIGHT_SEMI_BOLD : DWRITE_FONT_WEIGHT_NORMAL,
                DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL,
                fontSize, pLocale, &fmt);
        }
        if (fmt != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(fmt, 3))(fmt, center ? DWRITE_TEXT_ALIGNMENT_CENTER : DWRITE_TEXT_ALIGNMENT_LEADING);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(fmt, 4))(fmt, DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(fmt, 5))(fmt, DWRITE_WORD_WRAPPING_WRAP);
        }
        return fmt;
    }

    public IntPtr CreateTextLayout(string text, IntPtr format, float maxWidth, float maxHeight)
    {
        if (format == IntPtr.Zero) return IntPtr.Zero;
        IntPtr layout = IntPtr.Zero;
        fixed (char* pText = text)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, float, float, IntPtr*, int>)
                Slot(_dwriteFactory, 18))(_dwriteFactory, pText, (uint)text.Length, format, Math.Max(10f, maxWidth), Math.Max(10f, maxHeight), &layout);
        }
        return layout;
    }

    public float MeasureLayoutHeight(IntPtr layout)
    {
        if (layout == IntPtr.Zero) return 0;
        DWRITE_TEXT_METRICS m;
        ((delegate* unmanaged[Stdcall]<IntPtr, DWRITE_TEXT_METRICS*, int>)Slot(layout, 60))(layout, &m);
        return Math.Max(1f, m.Height);
    }

    public void DrawTextLayoutWithShadow(IntPtr layout, float x, float y, D2D1_COLOR_F fg, D2D1_COLOR_F shadow, float shadowRadius = 1.6f)
    {
        if (layout == IntPtr.Zero) return;
        IntPtr shBrush = CreateSolidBrush(shadow);
        IntPtr fgBrush = CreateSolidBrush(fg);
        try
        {
            if (shBrush != IntPtr.Zero && shadow.A > 0.01f)
            {
                D2D1_POINT_2F p1 = new(x - shadowRadius, y);
                D2D1_POINT_2F p2 = new(x + shadowRadius, y);
                D2D1_POINT_2F p3 = new(x, y - shadowRadius);
                D2D1_POINT_2F p4 = new(x, y + shadowRadius);
                ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_POINT_2F, IntPtr, IntPtr, uint, void>)Slot(_d2dContext, 28))(_d2dContext, p1, layout, shBrush, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_POINT_2F, IntPtr, IntPtr, uint, void>)Slot(_d2dContext, 28))(_d2dContext, p2, layout, shBrush, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_POINT_2F, IntPtr, IntPtr, uint, void>)Slot(_d2dContext, 28))(_d2dContext, p3, layout, shBrush, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_POINT_2F, IntPtr, IntPtr, uint, void>)Slot(_d2dContext, 28))(_d2dContext, p4, layout, shBrush, 0);
            }
            if (fgBrush != IntPtr.Zero)
            {
                D2D1_POINT_2F p0 = new(x, y);
                ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_POINT_2F, IntPtr, IntPtr, uint, void>)Slot(_d2dContext, 28))(_d2dContext, p0, layout, fgBrush, 0);
            }
        }
        finally
        {
            SafeRelease(ref shBrush);
            SafeRelease(ref fgBrush);
        }
    }

    public void DrawText(string text, IntPtr format, float x, float y, float w, float h, D2D1_COLOR_F fg, D2D1_COLOR_F shadow)
    {
        IntPtr layout = CreateTextLayout(text, format, w, h);
        if (layout == IntPtr.Zero) return;
        try
        {
            DrawTextLayoutWithShadow(layout, x, y, fg, shadow);
        }
        finally
        {
            SafeRelease(ref layout);
        }
    }

    public void PushFadeMaskLayer(float x, float y, float w, float h)
    {
        var stops = stackalloc D2D1_GRADIENT_STOP[4];
        stops[0] = new D2D1_GRADIENT_STOP { Position = 0.0f, Color = new D2D1_COLOR_F(0, 0, 0, 0f) };
        stops[1] = new D2D1_GRADIENT_STOP { Position = 0.22f, Color = new D2D1_COLOR_F(0, 0, 0, 1f) };
        stops[2] = new D2D1_GRADIENT_STOP { Position = 0.78f, Color = new D2D1_COLOR_F(0, 0, 0, 1f) };
        stops[3] = new D2D1_GRADIENT_STOP { Position = 1.0f, Color = new D2D1_COLOR_F(0, 0, 0, 0f) };

        IntPtr stopCol = IntPtr.Zero;
        IntPtr maskBrush = IntPtr.Zero;
        try
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_GRADIENT_STOP*, uint, uint, uint, IntPtr*, int>)
                Slot(_d2dContext, 9))(_d2dContext, stops, 4, D2D1_GAMMA_2_2, D2D1_EXTEND_MODE_CLAMP, &stopCol);
            if (stopCol == IntPtr.Zero) return;

            var lgProps = new D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES
            {
                StartPoint = new D2D1_POINT_2F(x, y),
                EndPoint = new D2D1_POINT_2F(x, y + h)
            };
            var bProps = new D2D1_BRUSH_PROPERTIES { Opacity = 1f, Transform = D2D1_MATRIX_3X2_F.Identity };
            ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES*, D2D1_BRUSH_PROPERTIES*, IntPtr, IntPtr*, int>)
                Slot(_d2dContext, 10))(_d2dContext, &lgProps, &bProps, stopCol, &maskBrush);
            if (maskBrush == IntPtr.Zero) return;

            var lp = new D2D1_LAYER_PARAMETERS1
            {
                ContentBounds = D2D1_RECT_F.FromXYWH(x, y, w, h),
                GeometricMask = IntPtr.Zero,
                MaskAntialiasMode = 0,
                MaskTransform = D2D1_MATRIX_3X2_F.Identity,
                Opacity = 1f,
                OpacityBrush = maskBrush,
                LayerOptions = 0
            };
            ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_LAYER_PARAMETERS1*, IntPtr, void>)Slot(_d2dContext, 86))(_d2dContext, &lp, IntPtr.Zero);
        }
        finally
        {
            SafeRelease(ref maskBrush);
            SafeRelease(ref stopCol);
        }
    }

    public void PopLayer()
        => ((delegate* unmanaged[Stdcall]<IntPtr, void>)Slot(_d2dContext, 41))(_d2dContext);

    public IntPtr LoadBitmapFromFile(string path, int maxViewW, int maxViewH, out int outW, out int outH)
    {
        outW = 0; outH = 0;
        if (_wicFactory == IntPtr.Zero || _d2dContext == IntPtr.Zero) return IntPtr.Zero;

        IntPtr decoder = IntPtr.Zero;
        IntPtr frame = IntPtr.Zero;
        IntPtr scaler = IntPtr.Zero;
        IntPtr converter = IntPtr.Zero;
        IntPtr d2dBmp = IntPtr.Zero;
        try
        {
            fixed (char* pPath = path)
            {
                if (((delegate* unmanaged[Stdcall]<IntPtr, char*, Guid*, uint, uint, IntPtr*, int>)
                    Slot(_wicFactory, 3))(_wicFactory, pPath, null, 0x80000000 /* GENERIC_READ */, 0, &decoder) < 0)
                    return IntPtr.Zero;
            }
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(decoder, 13))(decoder, 0, &frame) < 0)
                return IntPtr.Zero;

            uint pw, ph;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint*, uint*, int>)Slot(frame, 3))(frame, &pw, &ph);
            if (pw == 0 || ph == 0) return IntPtr.Zero;

            double maxDim = Math.Max(maxViewW, maxViewH) * 1.2;
            double scale = Math.Min(1.0, maxDim / Math.Max(pw, ph));
            uint targetW = Math.Max(64, (uint)Math.Round(pw * scale));
            uint targetH = Math.Max(64, (uint)Math.Round(ph * scale));
            outW = (int)targetW;
            outH = (int)targetH;

            IntPtr sourceForConvert = frame;
            if (scale < 0.99 && ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(_wicFactory, 11))(_wicFactory, &scaler) >= 0)
            {
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, int>)
                    Slot(scaler, 8))(scaler, frame, targetW, targetH, 2 /* Fant */) >= 0)
                {
                    sourceForConvert = scaler;
                }
            }

            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(_wicFactory, 10))(_wicFactory, &converter) < 0)
                return IntPtr.Zero;

            var fmt = GUID_WICPixelFormat32bppPBGRA;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, uint, IntPtr, double, uint, int>)
                Slot(converter, 8))(converter, sourceForConvert, &fmt, 0, IntPtr.Zero, 0.0, 0) < 0)
                return IntPtr.Zero;

            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)
                Slot(_d2dContext, 58))(_d2dContext, converter, IntPtr.Zero, &d2dBmp) < 0)
                return IntPtr.Zero;

            return d2dBmp;
        }
        finally
        {
            SafeRelease(ref converter);
            SafeRelease(ref scaler);
            SafeRelease(ref frame);
            SafeRelease(ref decoder);
        }
    }

    public void DrawSlideshowBitmap(
        IntPtr bmp, int bmpW, int bmpH,
        float viewW, float viewH, string fitSetting,
        float alpha, float kenScale, float kenShiftX, float kenShiftY)
    {
        if (bmp == IntPtr.Zero || alpha <= 0.001f || bmpW <= 0 || bmpH <= 0) return;

        double imgAspect = (double)bmpW / bmpH;
        double viewAspect = viewW / viewH;
        string mode = fitSetting;
        if (mode == "Smart")
        {
            double ratio = imgAspect > viewAspect ? imgAspect / viewAspect : viewAspect / imgAspect;
            mode = ratio <= 1.3 ? "Cover" : "BlurContain";
        }

        // 1) Blurred stationary overscan backdrop when BlurContain
        if (mode == "BlurContain" && _blurEffect != IntPtr.Zero)
        {
            float coverScale = Math.Max(viewW / bmpW, viewH / bmpH) * 1.15f;
            float dw = bmpW * coverScale;
            float dh = bmpH * coverScale;
            float dx = (viewW - dw) * 0.5f;
            float dy = (viewH - dh) * 0.5f;

            var m = new D2D1_MATRIX_3X2_F { M11 = coverScale, M22 = coverScale, M31 = dx, M32 = dy };
            ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_MATRIX_3X2_F*, void>)Slot(_d2dContext, 30))(_d2dContext, &m);

            // SetInput(0, bmp) -> slot 14
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int, void>)Slot(_blurEffect, 14))(_blurEffect, 0, bmp, 1);
            float stdDev = 28f;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, byte*, uint, int>)
                Slot(_blurEffect, 9))(_blurEffect, D2D1_GAUSSIANBLUR_PROP_STANDARD_DEVIATION, 0 /* UNKNOWN */, (byte*)&stdDev, 4);
            uint borderMode = D2D1_BORDER_MODE_HARD;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, byte*, uint, int>)
                Slot(_blurEffect, 9))(_blurEffect, D2D1_GAUSSIANBLUR_PROP_BORDER_MODE, 0, (byte*)&borderMode, 4);

            IntPtr outImg = IntPtr.Zero;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Slot(_blurEffect, 18))(_blurEffect, &outImg);
            if (outImg != IntPtr.Zero)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D2D1_POINT_2F*, D2D1_RECT_F*, uint, uint, void>)
                    Slot(_d2dContext, 83))(_d2dContext, outImg, null, null, D2D1_INTERPOLATION_MODE_LINEAR, 0);
                SafeRelease(ref outImg);
            }
            var id = D2D1_MATRIX_3X2_F.Identity;
            ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_MATRIX_3X2_F*, void>)Slot(_d2dContext, 30))(_d2dContext, &id);
        }

        // 2) Foreground bitmap with fit mode + Ken Burns transform around view center
        D2D1_RECT_F destRect;
        if (mode == "Stretch")
        {
            destRect = D2D1_RECT_F.FromXYWH(0, 0, viewW, viewH);
        }
        else if (mode == "Cover")
        {
            float s = Math.Max(viewW / bmpW, viewH / bmpH);
            float dw = bmpW * s;
            float dh = bmpH * s;
            destRect = D2D1_RECT_F.FromXYWH((viewW - dw) * 0.5f, (viewH - dh) * 0.5f, dw, dh);
        }
        else // Contain / BlurContain
        {
            float s = Math.Min(viewW / bmpW, viewH / bmpH);
            float dw = bmpW * s;
            float dh = bmpH * s;
            destRect = D2D1_RECT_F.FromXYWH((viewW - dw) * 0.5f, (viewH - dh) * 0.5f, dw, dh);
        }

        float cx = viewW * 0.5f;
        float cy = viewH * 0.5f;
        var kb = new D2D1_MATRIX_3X2_F
        {
            M11 = kenScale,
            M22 = kenScale,
            M31 = cx * (1f - kenScale) + kenShiftX,
            M32 = cy * (1f - kenScale) + kenShiftY
        };
        ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_MATRIX_3X2_F*, void>)Slot(_d2dContext, 30))(_d2dContext, &kb);

        var srcRect = D2D1_RECT_F.FromXYWH(0, 0, bmpW, bmpH);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D2D1_RECT_F*, float, uint, D2D1_RECT_F*, void>)
            Slot(_d2dContext, 26))(_d2dContext, bmp, &destRect, alpha, D2D1_INTERPOLATION_MODE_LINEAR, &srcRect);

        var id2 = D2D1_MATRIX_3X2_F.Identity;
        ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_MATRIX_3X2_F*, void>)Slot(_d2dContext, 30))(_d2dContext, &id2);
    }

    public void Dispose()
    {
        SafeRelease(ref _blurEffect);
        SafeRelease(ref _targetBitmap);
        SafeRelease(ref _wicFactory);
        SafeRelease(ref _dwriteFactory);
        SafeRelease(ref _dcompVisual);
        SafeRelease(ref _dcompTarget);
        SafeRelease(ref _dcompDevice);
        SafeRelease(ref _d2dContext);
        SafeRelease(ref _d2dDevice);
        SafeRelease(ref _d2dFactory);
        SafeRelease(ref _swapChain);
        SafeRelease(ref _dxgiDevice);
        SafeRelease(ref _d3dContext);
        SafeRelease(ref _d3dDevice);
    }
}
