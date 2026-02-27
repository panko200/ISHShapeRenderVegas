using SkiaSharp;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Numerics;
using System.Windows.Media;
using Iyahon_ShapeCore;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.DXGI;
using Vortice.Mathematics;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Controls;
using YukkuriMovieMaker.Exo;
using YukkuriMovieMaker.Player.Video;
using YukkuriMovieMaker.Plugin.Effects;

namespace ISHShapeRenderVegas
{
    [VideoEffect("ISH 3. 描画: ベガス", ["シェイプISH"], ["Vegas", "Render"])]
    internal class ShapeRenderVegasEffect : VideoEffectBase
    {
        public override string Label => "ISH 3. 描画: ベガス"; 
        
        [Display(GroupName = "ベガス", Name = "線の数")]
        [AnimationSlider("F0", "本", 1, 32)]
        public Animation Segments { get; } = new Animation(1, 1, 64); 
        
        [Display(GroupName = "ベガス", Name = "長さ(%)")]
        [AnimationSlider("F1", "%", 0.0f, 100.0f)]
        public Animation Length { get; } = new Animation(50.0f, 0.0f, 500.0f);

        [Display(GroupName = "ベガス", Name = "オフセット")]
        [AnimationSlider("F1", "%", -100.0f, 100.0f)]
        public Animation Offset { get; } = new Animation(0.0f, -100000.0f, 100000.0f);

        [Display(GroupName = "描画設定", Name = "最大の太さ")]
        [AnimationSlider("F1", "px", 1.0f, 100.0f)]
        public Animation MaxWidth { get; } = new Animation(10.0f, 1.0f, 200.0f); 
        
        [Display(GroupName = "描画設定", Name = "彗星感 (減衰)")]
        [AnimationSlider("F2", "", 0.1f, 5.0f)]
        public Animation Falloff { get; } = new Animation(1.5f, 0.1f, 10.0f); 
        
        [Display(GroupName = "描画設定", Name = "線の色")]
        [ColorPicker]
        public System.Windows.Media.Color LineColor { get => _lineColor; set => Set(ref _lineColor, value); }
        private System.Windows.Media.Color _lineColor = System.Windows.Media.Colors.Aqua;

        public override IEnumerable<string> CreateExoVideoFilters(int keyFrameIndex, ExoOutputDescription exoOutputDescription) => [];
        public override IVideoEffectProcessor CreateVideoEffect(IGraphicsDevicesAndContext devices) => new ShapeRenderVegasProcessor(devices, this);
        protected override IEnumerable<IAnimatable> GetAnimatables() => [Segments, Length, Offset, MaxWidth, Falloff];
    }

    internal class ShapeRenderVegasProcessor : IVideoEffectProcessor
    {
        private readonly IGraphicsDevicesAndContext _devices;
        private readonly ShapeRenderVegasEffect _item;
        private ID2D1Image? _input;
        private AffineTransform2D? _mapTransformEffect;
        private ID2D1Bitmap? _outD2DBitmap;
        private ID2D1Image? _transformOutput;
        private bool _isEffectReady = false;

        public ShapeRenderVegasProcessor(IGraphicsDevicesAndContext devices, ShapeRenderVegasEffect item)
        {
            _devices = devices; _item = item;
            _mapTransformEffect = new AffineTransform2D(_devices.DeviceContext);
            _transformOutput = _mapTransformEffect.Output;
        }

        public ID2D1Image Output => (_isEffectReady && _transformOutput != null) ? _transformOutput : (_input ?? throw new NullReferenceException());
        public void SetInput(ID2D1Image? input) { _input = input; }

        public DrawDescription Update(EffectDescription desc)
        {
            _isEffectReady = false;
            if (_input == null) return desc.DrawDescription;

            var dc = _devices.DeviceContext;
            var frame = desc.ItemPosition.Frame;
            var len = desc.ItemDuration.Frame;
            var fps = desc.FPS;
            var layer = desc.Layer;

            int segments = (int)_item.Segments.GetValue(frame, len, fps);
            float lengthRatio = (float)_item.Length.GetValue(frame, len, fps) / 100f;
            float offsetRatio = (float)_item.Offset.GetValue(frame, len, fps) / 100f;
            float maxWidth = (float)_item.MaxWidth.GetValue(frame, len, fps);
            float falloff = (float)_item.Falloff.GetValue(frame, len, fps);

            var c = _item.LineColor;
            SKColor color = new SKColor(c.R, c.G, c.B, c.A);

            using var path = ShapeManager.GetPath(layer, frame);
            if (path == null) return desc.DrawDescription;

            Vortice.RawRectF rawBounds;
            try { rawBounds = dc.GetImageLocalBounds(_input); } catch { return desc.DrawDescription; }
            int left = (int)Math.Floor(rawBounds.Left);
            int top = (int)Math.Floor(rawBounds.Top);
            int width = (int)Math.Ceiling(rawBounds.Right) - left;
            int height = (int)Math.Ceiling(rawBounds.Bottom) - top;

            var pathBounds = path.Bounds;
            float minX = Math.Min(0, pathBounds.Left); float minY = Math.Min(0, pathBounds.Top);
            float maxX = Math.Max(width, pathBounds.Right); float maxY = Math.Max(height, pathBounds.Bottom);

            int pad = (int)Math.Ceiling(maxWidth) + 10;
            int outW = (int)Math.Ceiling(maxX - minX) + pad * 2;
            int outH = (int)Math.Ceiling(maxY - minY) + pad * 2;
            float drawOffsetX = -minX + pad;
            float drawOffsetY = -minY + pad;

            using var outBitmap = new SKBitmap(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(outBitmap);
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(drawOffsetX, drawOffsetY);

            using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
            using var measure = new SKPathMeasure(path, forceClosed: false);

            do
            {
                float totalLength = measure.Length;
                if (totalLength == 0) continue;
                float tailLength = totalLength * lengthRatio;
                if (tailLength <= 0) continue;

                float step = 2.0f;
                for (int s = 0; s < segments; s++)
                {
                    float headPhase = ((float)s / segments) + offsetRatio;
                    for (float d = 0; d < tailLength; d += step)
                    {
                        float progress = 1.0f - (d / tailLength);
                        float t = MathF.Pow(progress, falloff);
                        float currentWidth = maxWidth * t;
                        byte alpha = (byte)Math.Clamp(color.Alpha * t, 0, 255);

                        if (currentWidth < 0.1f && alpha == 0) continue;
                        paint.StrokeWidth = currentWidth;
                        paint.Color = new SKColor(color.Red, color.Green, color.Blue, alpha);

                        float currentPos = (headPhase * totalLength - d) % totalLength;
                        if (currentPos < 0) currentPos += totalLength;

                        using var segPath = new SKPath();
                        float endPos = currentPos + step + 0.5f;

                        if (endPos > totalLength)
                        {
                            measure.GetSegment(currentPos, totalLength, segPath, true);
                            measure.GetSegment(0, endPos - totalLength, segPath, true);
                        }
                        else measure.GetSegment(currentPos, endPos, segPath, true);

                        canvas.DrawPath(segPath, paint);
                    }
                }
            } while (measure.NextContour());

            _outD2DBitmap?.Dispose();
            _outD2DBitmap = dc.CreateBitmap(new SizeI(outW, outH), outBitmap.GetPixels(), outBitmap.RowBytes, new BitmapProperties(new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));

            if (_mapTransformEffect != null && _outD2DBitmap != null)
            {
                _mapTransformEffect.SetInput(0, _outD2DBitmap, true);
                _mapTransformEffect.TransformMatrix = Matrix3x2.CreateTranslation(left - drawOffsetX, top - drawOffsetY);
                _isEffectReady = true;
            }
            return desc.DrawDescription;
        }

        public void ClearInput() { _input = null; _isEffectReady = false; _mapTransformEffect?.SetInput(0, null, true); }
        public void Dispose()
        {
            _transformOutput?.Dispose(); _transformOutput = null; _mapTransformEffect?.Dispose(); _mapTransformEffect = null;
            _outD2DBitmap?.Dispose(); _outD2DBitmap = null;
        }
    }
}