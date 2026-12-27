using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SpriteTool;

/// <summary>
/// Готовит кадры персонажа из превью-гифок артбука:
/// режет на кадры, выбивает белый фон заливкой от краёв,
/// приводит все клипы к одному холсту и пишет manifest.json.
///
///   SpriteTool info  &lt;файл.gif&gt;
///   SpriteTool build &lt;папка с gif&gt; &lt;папка вывода&gt; [--height 520] [--tol 14] [--only Standby,Bow]
/// </summary>
internal static class Program
{
    private sealed class Frame
    {
        public required byte[] Pixels;
        public int Width;
        public int Height;
    }

    private sealed class Clip
    {
        public required string Name;
        public required string SourceFile;
        public double Fps = 12;
        public Rectangle Bounds;
        public int SavedFrames;
    }

    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Usage();
            return 1;
        }

        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "info" => Info(args[1]),
                "build" => Build(
                    args[1],
                    args[2],
                    Option(args, "--height", 520),
                    Option(args, "--tol", 14),
                    TextOption(args, "--only")),
                _ => Unknown(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Ошибка: {ex.Message}");
            return 1;
        }
    }

    private static void Usage()
    {
        Console.WriteLine("SpriteTool info  <файл.gif>");
        Console.WriteLine("SpriteTool build <папка с gif> <папка вывода> [--height 520] [--tol 14] [--only A,B]");
        Console.WriteLine();
        Console.WriteLine("Пример:");
        Console.WriteLine("  SpriteTool build <gif-dir> <repo>\\src\\Companion.App\\assets\\character --height 520 --only Standby,Bow,Cheers");
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Неизвестная команда: {command}");
        Usage();
        return 1;
    }

    private static int Option(string[] args, string name, int fallback)
    {
        var index = Array.IndexOf(args, name);
        if (index < 0 || index + 1 >= args.Length) return fallback;
        return int.TryParse(args[index + 1], out var value) ? value : fallback;
    }

    private static string? TextOption(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        if (index < 0 || index + 1 >= args.Length) return null;
        return args[index + 1];
    }

    private static int Info(string path)
    {
        var frames = Decode(path, out var width, out var height, out var fps);

        Console.WriteLine($"Файл:   {path}");
        Console.WriteLine($"Кадров: {frames.Count}");
        Console.WriteLine($"Размер: {width} x {height}");
        Console.WriteLine($"FPS:    {fps:F2}");

        var bounds = Rectangle.Empty;
        foreach (var frame in frames)
        {
            KeyWhite(frame.Pixels, width, height, 14);
            var box = ComputeBounds(frame.Pixels, width, height);
            if (box.IsEmpty) continue;
            bounds = bounds.IsEmpty ? box : Rectangle.Union(bounds, box);
        }

        Console.WriteLine($"Персонаж: {bounds.Width} x {bounds.Height} в точке {bounds.X},{bounds.Y}");
        return 0;
    }

    private static int Build(string inputDir, string outputDir, int targetHeight, int tolerance, string? only)
    {
        if (!Directory.Exists(inputDir))
        {
            Console.Error.WriteLine($"Нет такой папки: {inputDir}");
            return 1;
        }

        var filters = (only ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var files = Directory.GetFiles(inputDir, "*.gif")
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Where(f => filters.Length == 0 ||
                        filters.Any(x => Path.GetFileName(f).Contains(x, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (files.Count == 0)
        {
            Console.Error.WriteLine("GIF не найдены.");
            return 1;
        }

        Console.WriteLine($"Файлов: {files.Count}, порог фона: {tolerance}, высота холста: {targetHeight}");
        Console.WriteLine();

        // Проход 1: вырезаем фон и считаем общую область персонажа.
        var clips = new List<Clip>();
        var union = Rectangle.Empty;

        foreach (var file in files)
        {
            var name = CleanName(file);
            var frames = Decode(file, out var width, out var height, out var fps);

            if (frames.Count == 0)
            {
                Console.WriteLine($"  {name}: нет кадров, пропуск");
                continue;
            }

            var bounds = Rectangle.Empty;

            foreach (var frame in frames)
            {
                KeyWhite(frame.Pixels, width, height, tolerance);
                var box = ComputeBounds(frame.Pixels, width, height);
                if (box.IsEmpty) continue;
                bounds = bounds.IsEmpty ? box : Rectangle.Union(bounds, box);
            }

            if (bounds.IsEmpty)
            {
                Console.WriteLine($"  {name}: персонаж не найден, пропуск");
                continue;
            }

            clips.Add(new Clip { Name = name, SourceFile = file, Fps = fps, Bounds = bounds });
            union = union.IsEmpty ? bounds : Rectangle.Union(union, bounds);

            Console.WriteLine($"  {name}: {frames.Count} кадров, {fps:F1} fps, персонаж {bounds.Width}x{bounds.Height}");
        }

        if (clips.Count == 0)
        {
            Console.Error.WriteLine("Ни одного клипа не собрано.");
            return 1;
        }

        var scale = (double)targetHeight / union.Height;
        var outWidth = Math.Max(1, (int)Math.Round(union.Width * scale));
        var outHeight = targetHeight;

        Console.WriteLine();
        Console.WriteLine($"Общая область {union.Width}x{union.Height} -> холст {outWidth}x{outHeight}");
        Console.WriteLine();

        // Проход 2: сохраняем кадры, все в одном холсте и с одной привязкой.
        foreach (var clip in clips)
        {
            var directory = Path.Combine(outputDir, clip.Name);
            Directory.CreateDirectory(directory);

            var frames = Decode(clip.SourceFile, out var width, out var height, out _);
            var index = 0;

            foreach (var frame in frames)
            {
                KeyWhite(frame.Pixels, width, height, tolerance);
                index++;

                var file = Path.Combine(directory, $"{index:D4}.png");
                SaveScaled(frame.Pixels, width, height, union, outWidth, outHeight, file);
            }

            clip.SavedFrames = index;
            Console.WriteLine($"  {clip.Name}: сохранено {index} кадров");
        }

        WriteManifest(outputDir, clips, outWidth, outHeight);

        Console.WriteLine();
        Console.WriteLine($"Готово. Холст {outWidth}x{outHeight}, клипов {clips.Count}.");
        Console.WriteLine($"Манифест: {Path.Combine(outputDir, "manifest.json")}");
        return 0;
    }

    private static void WriteManifest(string outputDir, List<Clip> clips, int width, int height)
    {
        var animations = new Dictionary<string, object>();

        foreach (var clip in clips)
        {
            animations[clip.Name] = new
            {
                frames = Enumerable.Range(1, clip.SavedFrames)
                    .Select(i => $"{clip.Name}/{i:D4}.png")
                    .ToArray(),
                fps = Math.Round(clip.Fps, 2),
                loop = true
            };
        }

        var manifest = new
        {
            canvas = new { width, height },
            animations
        };

        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outputDir, "manifest.json"), json);
    }

    /// <summary>Выбивает белый фон, до которого можно дойти от края кадра.</summary>
    private static void KeyWhite(byte[] pixels, int width, int height, int tolerance)
    {
        var threshold = 255 - tolerance;
        var visited = new bool[width * height];
        var stack = new int[width * height];
        var top = 0;

        void Push(int index)
        {
            if (visited[index]) return;
            visited[index] = true;
            stack[top++] = index;
        }

        for (var x = 0; x < width; x++)
        {
            Push(x);
            Push((height - 1) * width + x);
        }

        for (var y = 0; y < height; y++)
        {
            Push(y * width);
            Push(y * width + width - 1);
        }

        while (top > 0)
        {
            var index = stack[--top];
            var offset = index * 4;

            // B, G, R - порядок каналов в 32bppArgb
            if (pixels[offset + 2] < threshold ||
                pixels[offset + 1] < threshold ||
                pixels[offset] < threshold)
            {
                continue;
            }

            pixels[offset + 3] = 0;

            var x = index % width;
            var y = index / width;

            if (x > 0) Push(index - 1);
            if (x < width - 1) Push(index + 1);
            if (y > 0) Push(index - width);
            if (y < height - 1) Push(index + width);
        }
    }

    private static Rectangle ComputeBounds(byte[] pixels, int width, int height)
    {
        int minX = width, minY = height, maxX = -1, maxY = -1;

        for (var y = 0; y < height; y++)
        {
            var row = y * width * 4;

            for (var x = 0; x < width; x++)
            {
                if (pixels[row + x * 4 + 3] <= 8) continue;

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        return maxX < 0 ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
    }

    private static List<Frame> Decode(string path, out int width, out int height, out double fps)
    {
        var frames = new List<Frame>();

        using var image = Image.FromFile(path);
        width = image.Width;
        height = image.Height;

        var dimension = new FrameDimension(image.FrameDimensionsList[0]);
        var count = image.GetFrameCount(dimension);

        fps = 12;

        try
        {
            // 0x5100 = PropertyTagFrameDelay, по 4 байта на кадр, в сотых секунды
            var delays = image.GetPropertyItem(0x5100).Value;
            var total = 0;

            for (var i = 0; i < count && (i + 1) * 4 <= delays.Length; i++)
                total += BitConverter.ToInt32(delays, i * 4);

            var average = (double)total / Math.Max(1, count);
            if (average > 0) fps = 100.0 / average;
        }
        catch
        {
            // метаданных нет - остаётся значение по умолчанию
        }

        for (var i = 0; i < count; i++)
        {
            image.SelectActiveFrame(dimension, i);

            using var canvas = new Bitmap(width, height, PixelFormat.Format32bppArgb);

            using (var graphics = Graphics.FromImage(canvas))
            {
                graphics.Clear(Color.Transparent);
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.DrawImage(image, new Rectangle(0, 0, width, height));
            }

            frames.Add(new Frame { Pixels = ReadPixels(canvas), Width = width, Height = height });
        }

        return frames;
    }

    private static byte[] ReadPixels(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var stride = width * 4;

        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);

        try
        {
            var buffer = new byte[stride * height];

            if (data.Stride == stride)
            {
                Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            }
            else
            {
                for (var y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buffer, y * stride, stride);
            }

            return buffer;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static Bitmap ToBitmap(byte[] pixels, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var stride = width * 4;

        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);

        try
        {
            if (data.Stride == stride)
            {
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
            else
            {
                for (var y = 0; y < height; y++)
                    Marshal.Copy(pixels, y * stride, IntPtr.Add(data.Scan0, y * data.Stride), stride);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }

    private static void SaveScaled(byte[] pixels, int width, int height, Rectangle crop, int outWidth, int outHeight, string path)
    {
        using var source = ToBitmap(pixels, width, height);
        using var target = new Bitmap(outWidth, outHeight, PixelFormat.Format32bppArgb);

        using (var graphics = Graphics.FromImage(target))
        {
            graphics.Clear(Color.Transparent);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.DrawImage(source, new Rectangle(0, 0, outWidth, outHeight), crop, GraphicsUnit.Pixel);
        }

        target.Save(path, ImageFormat.Png);
    }

    private static string CleanName(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);

        foreach (var prefix in new[] { "3853367653_preview_", "3853367653_", "preview_" })
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            name = name[prefix.Length..];
            break;
        }

        var characters = name
            .Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_')
            .ToArray();

        return new string(characters);
    }
}
