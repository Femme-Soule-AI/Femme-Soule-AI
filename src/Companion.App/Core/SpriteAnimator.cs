using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Companion.Core;

/// <summary>
/// Проигрывает покадровые анимации персонажа.
/// Любой источник (GIF, PNG-секвенция, спрайт-лист) приводится к кадрам
/// одного размера холста, поэтому окно и попадание мышью работают одинаково.
///
/// Кадры декодируются лениво: в памяти живёт только окно вокруг текущего кадра.
/// Иначе 130 кадров 594x520 заняли бы ~160 МБ.
/// </summary>
public sealed class SpriteAnimator
{
    public sealed class CanvasSize
    {
        public int Width { get; set; } = 360;
        public int Height { get; set; } = 420;
    }

    public sealed class AnimationDef
    {
        public List<string> Frames { get; set; } = new();
        public double Fps { get; set; } = 12;
        public bool Loop { get; set; } = true;
        public string? Next { get; set; }
    }

    public sealed class Manifest
    {
        public CanvasSize Canvas { get; set; } = new();
        public Dictionary<string, AnimationDef> Animations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Слот кадра. Картинка и маска появляются при первом показе и потом вытесняются.</summary>
    private sealed class Frame
    {
        public string Path { get; init; } = "";
        public BitmapSource? Image { get; set; }
        public byte[]? Mask { get; set; }
        public int MaskWidth { get; set; }
        public int MaskHeight { get; set; }

        public bool IsReady => Image is not null;
    }

    private sealed class Clip
    {
        public required Frame[] Frames { get; init; }
        public double Fps { get; init; } = 12;
        public bool Loop { get; init; } = true;
        public string? Next { get; init; }
    }

    /// <summary>Сколько кадров вперёд держим готовыми.</summary>
    private const int PrefetchAhead = 2;

    /// <summary>Сколько кадров назад держим готовыми (на случай откатов).</summary>
    private const int KeepBehind = 1;

    private readonly Dictionary<string, Clip> _clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new();
    private readonly List<string> _idleVariants = new();
    private Clip? _current;
    private int _index;
    private string _name = "idle";

    public CanvasSize Canvas { get; private set; } = new();
    public string CurrentClip => _name;
    public bool UsingPlaceholder { get; private set; }

    /// <summary>Все клипы, начинающиеся с «idle» - из них выбирается случайная поза простоя.</summary>
    public IReadOnlyList<string> IdleVariants => _idleVariants;

    /// <summary>Есть ли в манифесте такой клип (иначе Play молча откатится на idle).</summary>
    public bool HasClip(string name) => _clips.ContainsKey(name);

    /// <summary>Картинка кадра и её маска прозрачности (для клик-сквозь).</summary>
    public event Action<BitmapSource, byte[], int, int>? FrameChanged;

    public SpriteAnimator(string characterDir)
    {
        _timer.Tick += OnTick;

        var manifestPath = Path.Combine(characterDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                LoadManifest(manifestPath, characterDir);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[manifest] {ex.Message}");
                _clips.Clear();
            }
        }

        if (_clips.Count == 0)
        {
            UsingPlaceholder = true;
            LoadPlaceholder();
        }

        _idleVariants.AddRange(_clips.Keys
            .Where(name => name.StartsWith("idle", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase));

        Play("idle");
    }

    private void LoadManifest(string manifestPath, string characterDir)
    {
        var json = File.ReadAllText(manifestPath);
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        var manifest = JsonSerializer.Deserialize<Manifest>(json, options)
                       ?? throw new InvalidDataException("manifest.json пустой");

        Canvas = manifest.Canvas.Width > 0 && manifest.Canvas.Height > 0
            ? manifest.Canvas
            : new CanvasSize();

        foreach (var pair in manifest.Animations)
        {
            var name = pair.Key;
            var def = pair.Value;
            var frames = new List<Frame>();

            foreach (var relative in def.Frames)
            {
                var path = Path.Combine(characterDir, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) continue;

                frames.Add(new Frame { Path = path });
            }

            if (frames.Count == 0) continue;

            _clips[name] = new Clip
            {
                Frames = frames.ToArray(),
                Fps = def.Fps > 0 ? def.Fps : 12,
                Loop = def.Loop,
                Next = def.Next
            };
        }

        if (_clips.Count == 0)
            throw new InvalidDataException("в манифесте нет ни одного кадра");
    }

    private void LoadPlaceholder()
    {
        Canvas = new CanvasSize { Width = 360, Height = 420 };

        _clips["idle"] = new Clip
        {
            Frames = BuildPlaceholder("idle", 12),
            Fps = 8,
            Loop = true
        };

        _clips["click"] = new Clip
        {
            Frames = BuildPlaceholder("click", 6),
            Fps = 14,
            Loop = false,
            Next = "idle"
        };

        _clips["talk"] = new Clip
        {
            Frames = BuildPlaceholder("talk", 8),
            Fps = 10,
            Loop = true
        };
    }

    private Frame[] BuildPlaceholder(string kind, int count)
    {
        var frames = new Frame[count];

        for (var i = 0; i < count; i++)
        {
            var source = PlaceholderArt.Render(Canvas.Width, Canvas.Height, kind, i, count);
            var frame = new Frame();
            Apply(frame, source);
            frames[i] = frame;
        }

        return frames;
    }

    private static BitmapSource LoadBitmap(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>
    /// Вписывает кадр в холст с сохранением пропорций и прижимает к «полу».
    /// Кадры, которые уже совпадают с холстом, берутся как есть.
    /// </summary>
    private void Apply(Frame frame, BitmapSource source)
    {
        var width = Canvas.Width;
        var height = Canvas.Height;

        BitmapSource image;

        var alreadyCanvas =
            source.PixelWidth == width &&
            source.PixelHeight == height &&
            (source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32);

        if (alreadyCanvas)
        {
            image = source;
        }
        else
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var scale = Math.Min((double)width / source.PixelWidth, (double)height / source.PixelHeight);
                var drawWidth = source.PixelWidth * scale;
                var drawHeight = source.PixelHeight * scale;
                var x = (width - drawWidth) / 2;
                var y = height - drawHeight; // прижимаем к «полу»
                dc.DrawImage(source, new Rect(x, y, drawWidth, drawHeight));
            }

            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            target.Freeze();
            image = target;
        }

        var (mask, maskWidth, maskHeight) = BuildMask(image);

        frame.Image = image;
        frame.Mask = mask;
        frame.MaskWidth = maskWidth;
        frame.MaskHeight = maskHeight;
    }

    /// <summary>Маска в половинном разрешении: 1 байт на блок 2x2 - этого хватает для мыши.</summary>
    private static (byte[] Mask, int Width, int Height) BuildMask(BitmapSource image)
    {
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var stride = width * 4;
        var buffer = new byte[stride * height];

        if (image.Format == PixelFormats.Bgra32 || image.Format == PixelFormats.Pbgra32)
            image.CopyPixels(buffer, stride, 0);
        else
            new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0).CopyPixels(buffer, stride, 0);

        var maskWidth = (width + 1) / 2;
        var maskHeight = (height + 1) / 2;
        var mask = new byte[maskWidth * maskHeight];

        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            var maskRow = (y / 2) * maskWidth;

            for (var x = 0; x < width; x++)
            {
                var alpha = buffer[row + x * 4 + 3]; // Bgra32 / Pbgra32: B,G,R,A
                if (alpha == 0) continue;

                var index = maskRow + x / 2;
                if (alpha > mask[index]) mask[index] = alpha;
            }
        }

        return (mask, maskWidth, maskHeight);
    }

    private void Ensure(Frame frame)
    {
        if (frame.IsReady || frame.Path.Length == 0) return;
        Apply(frame, LoadBitmap(frame.Path));
    }

    /// <summary>Готовит кадр и пару следующих, потом отпускает далёкие.</summary>
    private void Warm()
    {
        if (_current is null) return;

        var frames = _current.Frames;

        for (var offset = 0; offset <= PrefetchAhead; offset++)
        {
            var target = _index + offset;

            if (target >= frames.Length)
            {
                if (!_current.Loop) break;
                target %= frames.Length;
            }

            Ensure(frames[target]);
        }

        // вытесняем всё, что дальше окна - иначе память растёт с длиной клипа
        for (var i = 0; i < frames.Length; i++)
        {
            if (i >= _index - KeepBehind && i <= _index + PrefetchAhead) continue;
            if (!_current.Loop && i < _index) continue;

            frames[i].Image = null;
            frames[i].Mask = null;
        }
    }

    private static void Release(Clip clip)
    {
        foreach (var frame in clip.Frames)
        {
            frame.Image = null;
            frame.Mask = null;
        }
    }

    public void Play(string name)
    {
        if (!_clips.TryGetValue(name, out var clip))
        {
            if (_clips.Count == 0) return;

            // нет запрошенного клипа - откатываемся на idle, иначе на первый доступный
            if (_clips.TryGetValue("idle", out var idle))
            {
                name = "idle";
                clip = idle;
            }
            else
            {
                name = _clips.Keys.First();
                clip = _clips[name];
            }
        }

        // уже играет этот зацикленный клип - не перезапускаем
        if (ReferenceEquals(_current, clip) && clip.Loop) return;

        var previous = _current;

        _current = clip;
        _name = name;
        _index = 0;
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(16, 1000.0 / clip.Fps));
        _timer.Start();

        if (previous is not null && !ReferenceEquals(previous, clip))
            Release(previous);

        Emit();
    }

    public void Stop() => _timer.Stop();

    /// <summary>Отправить текущий кадр подписчикам (после подписки на событие).</summary>
    public void Refresh() => Emit();

    private void OnTick(object? sender, EventArgs e)
    {
        if (_current is null) return;

        _index++;

        if (_index >= _current.Frames.Length)
        {
            if (_current.Loop)
            {
                _index = 0;
            }
            else
            {
                var next = _current.Next;
                _current = null;
                Play(string.IsNullOrWhiteSpace(next) ? "idle" : next);
                return;
            }
        }

        Emit();
    }

    private void Emit()
    {
        if (_current is null || _current.Frames.Length == 0) return;

        var frame = _current.Frames[Math.Min(_index, _current.Frames.Length - 1)];

        Ensure(frame);
        Warm();

        if (frame.Image is null) return;

        FrameChanged?.Invoke(
            frame.Image,
            frame.Mask ?? Array.Empty<byte>(),
            frame.MaskWidth,
            frame.MaskHeight);
    }
}
