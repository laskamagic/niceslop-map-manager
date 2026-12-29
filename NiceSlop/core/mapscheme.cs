using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using SkiaSharp;
using SteamDatabase.ValvePak;
using ValveKeyValue;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;

namespace NiceSlop.Core;

/// <summary>Одна из трёх ортогональных 2D-проекций геометрии карты.</summary>
public enum MapSchemeProjection
{
    Top,
    Front,
    Side,
}

/// <summary>Оси конкретной проекции: горизонталь, вертикаль на экране и ось цвета.</summary>
public readonly struct MapSchemeProjectionAxes
{
    public MapSchemeProjectionAxes(int horizontal, int vertical, int depth, string title, string depthAxisName)
    {
        Horizontal = horizontal;
        Vertical = vertical;
        Depth = depth;
        Title = title;
        DepthAxisName = depthAxisName;
    }

    public int Horizontal { get; }
    public int Vertical { get; }
    public int Depth { get; }
    public string Title { get; }
    public string DepthAxisName { get; }
}

/// <summary>Подписи и оси трёх проекций: Top (X/Y), Front (Y/Z) и Side (X/Z).</summary>
public static class MapSchemeProjectionInfo
{
    public static IReadOnlyList<MapSchemeProjection> All { get; } = new[]
    {
        MapSchemeProjection.Top,
        MapSchemeProjection.Front,
        MapSchemeProjection.Side,
    };

    public static MapSchemeProjectionAxes Get(MapSchemeProjection projection)
    {
        return projection switch
        {
            MapSchemeProjection.Front => new MapSchemeProjectionAxes(1, 2, 0, "Front (Y/Z)", "X"),
            MapSchemeProjection.Side => new MapSchemeProjectionAxes(0, 2, 1, "Side (X/Z)", "Y"),
            _ => new MapSchemeProjectionAxes(0, 1, 2, "Top (X/Y)", "Z"),
        };
    }
}

/// <summary>Готовая PNG-проекция геометрии и число нарисованных треугольников.</summary>
public sealed class MapSchemeProjectionData
{
    public MapSchemeProjection Projection { get; init; }
    public byte[] Png { get; init; } = Array.Empty<byte>();
    public int Width { get; init; }
    public int Height { get; init; }
    public long DrawnTriangleCount { get; init; }
    public bool HasGeometry => Png.Length > 0;
}

/// <summary>Готовая 2D-схема карты: три ортогональные проекции одной геометрии.</summary>
public sealed class MapSchemeData
{
    public bool HasGeometry { get; init; }
    public IReadOnlyDictionary<MapSchemeProjection, MapSchemeProjectionData> Projections { get; init; } =
        new Dictionary<MapSchemeProjection, MapSchemeProjectionData>();
    public int TriangleCount { get; init; }
    public int ModelCount { get; init; }
    public Vector3 Min { get; init; }
    public Vector3 Max { get; init; }

    public MapSchemeProjectionData? GetProjection(MapSchemeProjection projection)
    {
        return Projections.TryGetValue(projection, out var data) ? data : null;
    }
}

/// <summary>
/// Строит 2D-схему карты из настоящей геометрии: читает worldnodes и модели через
/// ValveResourceFormat и один раз проецирует треугольники на три плоскости:
/// Top (X/Y), Front (Y/Z) и Side (X/Z). Цвет зависит от оси, перпендикулярной плоскости.
/// Это не точки сущностей и не текстура радара, а отдельный рендер геометрии карты.
/// </summary>
public static class MapSchemeBuilder
{
    public const int ImageSize = 1200;
    private const int BandCount = 32;
    private const float MarginFactor = 0.035f;

    private static readonly ConcurrentDictionary<string, MapSchemeData> Cache = new(StringComparer.Ordinal);
    private static readonly Regex PartSuffix = new(
        @"^(?<stem>.+)_(?<part>\d{3})\.vpk$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private sealed class MeshGeometry
    {
        public Vector3[] Positions { get; init; } = Array.Empty<Vector3>();
        public int[] Indices { get; init; } = Array.Empty<int>();
        public Vector3 Min { get; init; }
        public Vector3 Max { get; init; }
    }

    private sealed class PackageSession : IDisposable
    {
        public PackageSession(Package package, List<PackageEntry> entries, MemoryStream? stream)
        {
            Package = package;
            Entries = entries;
            Stream = stream;
            ByPath = new Dictionary<string, PackageEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                var path = EntryPath(entry);
                if (path.Length > 0)
                {
                    ByPath[path] = entry;
                }
            }
        }

        public Package Package { get; }
        public List<PackageEntry> Entries { get; }
        public MemoryStream? Stream { get; }
        public Dictionary<string, PackageEntry> ByPath { get; }

        public void Dispose()
        {
            Package.Dispose();
            Stream?.Dispose();
        }
    }

    /// <summary>Строит схему из папки Workshop/VPK-файла. cacheKey позволяет переиспользовать готовый PNG.</summary>
    public static MapSchemeData Build(string source, string? mapName = null, string? cacheKey = null,
        CancellationToken token = default, int size = ImageSize, int maxThreads = 0)
    {
        size = Math.Clamp(size, 256, 2048);
        maxThreads = Math.Clamp(maxThreads <= 0 ? Math.Min(2, Environment.ProcessorCount) : maxThreads, 1, 8);
        var key = cacheKey is null
            ? null
            : cacheKey + "|" + size.ToString(CultureInfo.InvariantCulture);
        if (key is not null && Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        token.ThrowIfCancellationRequested();
        var data = BuildCore(source, mapName, token, size, maxThreads);
        if (key is not null)
        {
            if (Cache.Count > 96)
            {
                Cache.Clear();
            }
            Cache[key] = data;
        }
        return data;
    }

    private static MapSchemeData BuildCore(string source, string? mapName, CancellationToken token, int size,
        int maxThreads)
    {
        var archives = MapArchives(source);
        foreach (var archive in archives)
        {
            token.ThrowIfCancellationRequested();
            var session = OpenGeometryArchive(archive, mapName, token);
            if (session is null)
            {
                continue;
            }
            try
            {
                var data = BuildFromSession(session, token, size, maxThreads);
                if (data.HasGeometry)
                {
                    return data;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // Повреждённый VPK не должен мешать попробовать следующий архив.
            }
            finally
            {
                session.Dispose();
            }
        }
        return new MapSchemeData();
    }

    private static List<string> MapArchives(string source)
    {
        var result = new List<string>();
        try
        {
            if (Directory.Exists(source))
            {
                foreach (var path in Directory.EnumerateFiles(source, "*.vpk", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(path);
                    var part = PartSuffix.Match(name);
                    if (part.Success)
                    {
                        var dir = Path.Combine(source, part.Groups["stem"].Value + "_dir.vpk");
                        if (File.Exists(dir))
                        {
                            continue;
                        }
                    }
                    result.Add(path);
                }
                result = result
                    .OrderBy(path => Path.GetFileName(path).EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            else if (File.Exists(source))
            {
                result.Add(source);
            }
        }
        catch (Exception)
        {
            // Недоступная папка карты оставит пустую схему.
        }
        return result;
    }

    private static PackageSession? OpenGeometryArchive(string path, string? mapName, CancellationToken token)
    {
        Package? outer = null;
        try
        {
            var current = new Package();
            outer = current;
            current.Read(path);
            var entries = Flatten(current);
            if (HasGeometry(entries))
            {
                return new PackageSession(current, entries, null);
            }
            var nested = entries
                .Where(entry => string.Equals(entry.TypeName, "vpk", StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => NestedScore(entry, mapName))
                .ThenByDescending(entry => entry.TotalLength)
                .ToList();
            foreach (var entry in nested)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    current.ReadEntry(entry, out var bytes, false);
                    if (bytes is null || bytes.Length == 0)
                    {
                        continue;
                    }
                    var stream = new MemoryStream(bytes, writable: false);
                    var inner = new Package();
                    try
                    {
                        inner.SetFileName("nested.vpk");
                        inner.Read(stream);
                        var innerEntries = Flatten(inner);
                        if (HasGeometry(innerEntries))
                        {
                            var session = new PackageSession(inner, innerEntries, stream);
                            current.Dispose();
                            outer = null;
                            return session;
                        }
                    }
                    catch (Exception)
                    {
                        // Вложенный VPK может быть частью разделённого архива; пробуем следующий.
                    }
                    inner.Dispose();
                    stream.Dispose();
                }
                catch (Exception)
                {
                    // Один вложенный архив не должен скрывать остальные.
                }
            }
            current.Dispose();
            outer = null;
            return null;
        }
        catch (OperationCanceledException)
        {
            outer?.Dispose();
            throw;
        }
        catch (Exception)
        {
            outer?.Dispose();
            return null;
        }
    }

    private static int NestedScore(PackageEntry entry, string? mapName)
    {
        var name = entry.FileName;
        if (!string.IsNullOrWhiteSpace(mapName) &&
            name.Contains(mapName, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        // В Workshop-архиве рядом с картой часто лежит отдельный VPK неба.
        // Он тоже содержит worldnodes, но модель карты в него не входит.
        return name.Contains("skybox", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
    }

    private static List<PackageEntry> Flatten(Package package)
    {
        return package.Entries?.Values.SelectMany(list => list).ToList() ?? new List<PackageEntry>();
    }

    private static bool HasGeometry(List<PackageEntry> entries)
    {
        return entries.Any(entry => string.Equals(entry.TypeName, "vwnod_c", StringComparison.OrdinalIgnoreCase)) &&
               entries.Any(entry => string.Equals(entry.TypeName, "vmdl_c", StringComparison.OrdinalIgnoreCase));
    }

    private static string EntryPath(PackageEntry entry)
    {
        var path = string.IsNullOrEmpty(entry.DirectoryName)
            ? entry.FileName
            : entry.DirectoryName + "/" + entry.FileName;
        return path.Replace('\\', '/').TrimStart('/');
    }

    private static MapSchemeData BuildFromSession(PackageSession session, CancellationToken token, int size,
        int maxThreads)
    {
        var placementModels = new List<(string ModelName, Matrix4x4 Matrix)>();
        var uniqueModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nodeEntry in session.Entries
                     .Where(entry => string.Equals(entry.TypeName, "vwnod_c", StringComparison.OrdinalIgnoreCase))
                     .ToList())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                session.Package.ReadEntry(nodeEntry, out var nodeBytes, false);
                if (nodeBytes is null || nodeBytes.Length == 0)
                {
                    continue;
                }
                using var nodeStream = new MemoryStream(nodeBytes, writable: false);
                using var nodeResource = new ValveResourceFormat.Resource();
                nodeResource.Read(nodeStream);
                if (nodeResource.DataBlock is not WorldNode node)
                {
                    continue;
                }
                foreach (var sceneObject in node.SceneObjects.Concat(node.AggregateSceneObjects))
                {
                    string modelName;
                    try
                    {
                        modelName = sceneObject.GetStringProperty("m_renderableModel");
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(modelName))
                    {
                        continue;
                    }
                    Matrix4x4 matrix;
                    try
                    {
                        matrix = sceneObject.GetArray("m_vTransform").ToMatrix4x4();
                    }
                    catch (Exception)
                    {
                        matrix = Matrix4x4.Identity;
                    }
                    placementModels.Add((modelName, matrix));
                    uniqueModels.Add(modelName);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // Один битый worldnode не должен скрывать остальные части карты.
            }
        }
        if (placementModels.Count == 0)
        {
            return new MapSchemeData();
        }
        var modelBytes = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var modelName in uniqueModels)
        {
            token.ThrowIfCancellationRequested();
            modelBytes[modelName] = ReadModelBytes(session, modelName);
        }
        var geometryByModel = new ConcurrentDictionary<string, List<MeshGeometry>>(StringComparer.OrdinalIgnoreCase);
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxThreads,
            CancellationToken = token,
        };
        Parallel.ForEach(modelBytes, options, pair =>
        {
            if (pair.Value is null)
            {
                return;
            }
            var meshes = ParseModelGeometry(pair.Value, token);
            if (meshes is { Count: > 0 })
            {
                geometryByModel[pair.Key] = meshes;
            }
        });
        var placements = new List<(List<MeshGeometry> Meshes, Matrix4x4 Matrix)>(placementModels.Count);
        foreach (var (modelName, matrix) in placementModels)
        {
            if (geometryByModel.TryGetValue(modelName, out var meshes) && meshes.Count > 0)
            {
                placements.Add((meshes, matrix));
            }
        }
        if (placements.Count == 0)
        {
            return new MapSchemeData();
        }
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        long triangleCount = 0;
        foreach (var (meshes, matrix) in placements)
        {
            foreach (var mesh in meshes)
            {
                triangleCount += mesh.Indices.Length / 3;
                IncludeBounds(mesh.Min, mesh.Max, matrix, ref min, ref max);
            }
        }
        if (triangleCount == 0 || !IsFinite(min) || !IsFinite(max))
        {
            return new MapSchemeData();
        }
        var renders = new ProjectionRender[MapSchemeProjectionInfo.All.Count];
        for (var index = 0; index < renders.Length; index++)
        {
            renders[index] = new ProjectionRender(MapSchemeProjectionInfo.All[index], min, max, size);
        }
        try
        {
            long checkedTriangles = 0;
            foreach (var (meshes, matrix) in placements)
            {
                foreach (var mesh in meshes)
                {
                    var positions = mesh.Positions;
                    var indices = mesh.Indices;
                    for (var i = 0; i + 2 < indices.Length; i += 3)
                    {
                        token.ThrowIfCancellationRequested();
                        checkedTriangles++;
                        if ((checkedTriangles & 0xFFF) == 0 && token.IsCancellationRequested)
                        {
                            return new MapSchemeData();
                        }
                        var ia = indices[i];
                        var ib = indices[i + 1];
                        var ic = indices[i + 2];
                        if (ia < 0 || ia >= positions.Length || ib < 0 || ib >= positions.Length ||
                            ic < 0 || ic >= positions.Length)
                        {
                            continue;
                        }
                        var a = Vector3.Transform(positions[ia], matrix);
                        var b = Vector3.Transform(positions[ib], matrix);
                        var c = Vector3.Transform(positions[ic], matrix);
                        if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c))
                        {
                            continue;
                        }
                        var edgeMax = MathF.Max(Vector3.Distance(a, b),
                            MathF.Max(Vector3.Distance(b, c), Vector3.Distance(c, a)));
                        foreach (var render in renders)
                        {
                            render.AddTriangle(a, b, c, edgeMax);
                        }
                    }
                }
            }
            var projections = new Dictionary<MapSchemeProjection, MapSchemeProjectionData>();
            foreach (var render in renders)
            {
                var rendered = render.Encode();
                if (rendered is null)
                {
                    return new MapSchemeData();
                }
                projections[render.Projection] = rendered;
            }
            return new MapSchemeData
            {
                HasGeometry = true,
                Projections = projections,
                TriangleCount = (int)Math.Min(int.MaxValue, triangleCount),
                ModelCount = geometryByModel.Count,
                Min = min,
                Max = max,
            };
        }
        finally
        {
            foreach (var render in renders)
            {
                render.Dispose();
            }
        }
    }

    private sealed class ProjectionRender : IDisposable
    {
        private readonly int _width;
        private readonly int _height;
        private readonly SKPathBuilder[] _fills = new SKPathBuilder[BandCount];
        private readonly SKPathBuilder[] _lines = new SKPathBuilder[BandCount];
        private readonly float _scale;
        private readonly float _offsetHorizontal;
        private readonly float _offsetVertical;
        private readonly float _minHorizontal;
        private readonly float _minVertical;
        private readonly float _minDepth;
        private readonly float _extentDepth;
        private long _drawn;

        public ProjectionRender(MapSchemeProjection projection, Vector3 min, Vector3 max, int size)
        {
            Projection = projection;
            Axes = MapSchemeProjectionInfo.Get(projection);
            _minHorizontal = Component(min, Axes.Horizontal);
            _minVertical = Component(min, Axes.Vertical);
            _minDepth = Component(min, Axes.Depth);
            var maxHorizontal = Component(max, Axes.Horizontal);
            var maxVertical = Component(max, Axes.Vertical);
            var maxDepth = Component(max, Axes.Depth);
            var extentHorizontal = Math.Max(1f, maxHorizontal - _minHorizontal);
            var extentVertical = Math.Max(1f, maxVertical - _minVertical);
            _extentDepth = Math.Max(1f, maxDepth - _minDepth);
            var margin = size * MarginFactor;
            var available = size - margin * 2f;
            _scale = Math.Min(available / extentHorizontal, available / extentVertical);
            // Wide front and side views must not sit in a tiny strip of a square:
            // the PNG follows the real aspect ratio of the selected plane.
            _width = Math.Clamp((int)MathF.Ceiling(extentHorizontal * _scale + margin * 2f), 64, size);
            _height = Math.Clamp((int)MathF.Ceiling(extentVertical * _scale + margin * 2f), 64, size);
            _offsetHorizontal = (_width - extentHorizontal * _scale) / 2f;
            _offsetVertical = (_height - extentVertical * _scale) / 2f;
            for (var band = 0; band < BandCount; band++)
            {
                _fills[band] = new SKPathBuilder();
                _lines[band] = new SKPathBuilder();
            }
        }

        public MapSchemeProjection Projection { get; }
        public MapSchemeProjectionAxes Axes { get; }

        public void AddTriangle(Vector3 a, Vector3 b, Vector3 c, float edgeMax)
        {
            var ha = Component(a, Axes.Horizontal);
            var hb = Component(b, Axes.Horizontal);
            var hc = Component(c, Axes.Horizontal);
            var va = Component(a, Axes.Vertical);
            var vb = Component(b, Axes.Vertical);
            var vc = Component(c, Axes.Vertical);
            var area2d = Math.Abs((hb - ha) * (vc - va) - (hc - ha) * (vb - va)) * 0.5f * _scale * _scale;
            if (area2d < 0.25f && edgeMax < 24f)
            {
                return;
            }
            var x1 = _offsetHorizontal + (ha - _minHorizontal) * _scale;
            var y1 = _height - (_offsetVertical + (va - _minVertical) * _scale);
            var x2 = _offsetHorizontal + (hb - _minHorizontal) * _scale;
            var y2 = _height - (_offsetVertical + (vb - _minVertical) * _scale);
            var x3 = _offsetHorizontal + (hc - _minHorizontal) * _scale;
            var y3 = _height - (_offsetVertical + (vc - _minVertical) * _scale);
            var averageDepth = (Component(a, Axes.Depth) + Component(b, Axes.Depth) +
                                Component(c, Axes.Depth)) / 3f;
            var band = Math.Clamp((int)((averageDepth - _minDepth) / _extentDepth * (BandCount - 1)), 0, BandCount - 1);
            if (area2d < 0.25f)
            {
                // Ребро, повёрнутое к камере боком, заполнением не нарисуешь: в проекции
                // оно превращается в отрезок. Контур сохраняет стены и полы на Front и Side.
                var lines = _lines[band];
                lines.MoveTo(x1, y1);
                lines.LineTo(x2, y2);
                lines.LineTo(x3, y3);
                lines.Close();
            }
            else
            {
                var fill = _fills[band];
                fill.MoveTo(x1, y1);
                fill.LineTo(x2, y2);
                fill.LineTo(x3, y3);
                fill.Close();
            }
            _drawn++;
        }

        public MapSchemeProjectionData? Encode()
        {
            using var bitmap = new SKBitmap(_width, _height);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(new SKColor(14, 22, 32));
                for (var band = 0; band < BandCount; band++)
                {
                    using var path = _fills[band].Snapshot();
                    using var paint = new SKPaint
                    {
                        IsAntialias = false,
                        Style = SKPaintStyle.Fill,
                        Color = DepthColor(band / (float)(BandCount - 1)),
                    };
                    canvas.DrawPath(path, paint);
                }
                for (var band = 0; band < BandCount; band++)
                {
                    using var path = _lines[band].Snapshot();
                    using var paint = new SKPaint
                    {
                        IsAntialias = false,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 1,
                        Color = DepthColor(band / (float)(BandCount - 1)).WithAlpha(255),
                    };
                    canvas.DrawPath(path, paint);
                }
                using var border = new SKPaint
                {
                    Color = new SKColor(53, 87, 113),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1,
                };
                canvas.DrawRect(0, 0, _width - 1, _height - 1, border);
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            if (encoded is null || encoded.Size == 0)
            {
                return null;
            }
            return new MapSchemeProjectionData
            {
                Projection = Projection,
                Png = encoded.ToArray(),
                Width = _width,
                Height = _height,
                DrawnTriangleCount = _drawn,
            };
        }

        private static float Component(Vector3 value, int axis)
        {
            return axis switch
            {
                0 => value.X,
                1 => value.Y,
                _ => value.Z,
            };
        }

        public void Dispose()
        {
            for (var band = 0; band < BandCount; band++)
            {
                _fills[band].Dispose();
                _lines[band].Dispose();
            }
        }
    }

    private static byte[]? ReadModelBytes(PackageSession session, string modelName)
    {
        var path = modelName.Replace('\\', '/').TrimStart('/');
        if (path.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^5];
        }
        if (path.EndsWith(".vmdl_c", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^7];
        }
        if (!session.ByPath.TryGetValue(path, out var modelEntry) ||
            !string.Equals(modelEntry.TypeName, "vmdl_c", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            session.Package.ReadEntry(modelEntry, out var modelBytes, false);
            return modelBytes is { Length: > 0 } ? modelBytes : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<MeshGeometry>? ParseModelGeometry(byte[] modelBytes, CancellationToken token)
    {
        try
        {
            using var modelStream = new MemoryStream(modelBytes, writable: false);
            using var modelResource = new ValveResourceFormat.Resource();
            modelResource.Read(modelStream);
            if (modelResource.DataBlock is not Model model)
            {
                return null;
            }
            var meshes = new List<MeshGeometry>();
            foreach (var (mesh, lod, name) in model.GetEmbeddedMeshes())
            {
                token.ThrowIfCancellationRequested();
                var geometries = ExtractMeshGeometry(mesh, token);
                if (geometries.Count > 0)
                {
                    meshes.AddRange(geometries);
                }
            }
            return meshes.Count > 0 ? meshes : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<MeshGeometry> ExtractMeshGeometry(Mesh mesh, CancellationToken token)
    {
        var result = new List<MeshGeometry>();
        var sceneObjects = mesh.Data.GetArray("m_sceneObjects");
        foreach (var sceneObject in sceneObjects)
        {
            List<KVObject>? drawCalls;
            try
            {
                drawCalls = sceneObject.GetArray("m_drawCalls").ToList();
            }
            catch (Exception)
            {
                continue;
            }
            foreach (var drawCall in drawCalls)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var primitive = drawCall.GetStringProperty("m_nPrimitiveType");
                    if (primitive.Length > 0 &&
                        !primitive.Contains("TRIANGLES", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var indexInfo = drawCall.GetSubCollection("m_indexBuffer");
                    if (indexInfo is null)
                    {
                        continue;
                    }
                    var indexBufferIndex = indexInfo.GetInt32Property("m_hBuffer");
                    if (indexBufferIndex < 0 || indexBufferIndex >= mesh.VBIB.IndexBuffers.Count)
                    {
                        continue;
                    }
                    var indexBuffer = mesh.VBIB.IndexBuffers[indexBufferIndex];
                    var start = drawCall.GetInt32Property("m_nStartIndex");
                    var count = drawCall.GetInt32Property("m_nIndexCount");
                    if (count < 3 || start < 0 || start + count > indexBuffer.ElementCount)
                    {
                        continue;
                    }
                    var baseVertex = drawCall.GetInt32Property("m_nBaseVertex");
                    var positionBufferIndex = -1;
                    var hasPosition = false;
                    VBIB.RenderInputLayoutField positionField = default;
                    foreach (var vbInfo in drawCall.GetArray("m_vertexBuffers"))
                    {
                        var vbIndex = vbInfo.GetInt32Property("m_hBuffer");
                        if (vbIndex < 0 || vbIndex >= mesh.VBIB.VertexBuffers.Count)
                        {
                            continue;
                        }
                        var vb = mesh.VBIB.VertexBuffers[vbIndex];
                        if (vb.InputLayoutFields is null)
                        {
                            continue;
                        }
                        foreach (var field in vb.InputLayoutFields)
                        {
                            if (field.SemanticName == "POSITION" && field.SemanticIndex == 0)
                            {
                                positionBufferIndex = vbIndex;
                                positionField = field;
                                hasPosition = true;
                                break;
                            }
                        }
                        if (hasPosition)
                        {
                            break;
                        }
                    }
                    if (!hasPosition || positionBufferIndex < 0)
                    {
                        continue;
                    }
                    var positions = VBIB.GetVector3AttributeArray(mesh.VBIB.VertexBuffers[positionBufferIndex],
                        positionField);
                    if (positions.Length == 0)
                    {
                        continue;
                    }
                    var indices = GltfModelExporter.ReadIndices(indexBuffer, start, count, baseVertex);
                    if (!TryBounds(positions, out var min, out var max) || indices.Length < 3)
                    {
                        continue;
                    }
                    result.Add(new MeshGeometry
                    {
                        Positions = positions,
                        Indices = indices,
                        Min = min,
                        Max = max,
                    });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    // Один некорректный draw call не ломает остальную модель.
                }
            }
        }
        if (result.Count == 0)
        {
            // Резерв для моделей без разобранных draw call: первый буфер позиций и индексов.
            try
            {
                var vbIndex = -1;
                var hasPosition = false;
                VBIB.RenderInputLayoutField positionField = default;
                for (var bufferIndex = 0; bufferIndex < mesh.VBIB.VertexBuffers.Count; bufferIndex++)
                {
                    var candidate = mesh.VBIB.VertexBuffers[bufferIndex];
                    if (candidate.InputLayoutFields is null)
                    {
                        continue;
                    }
                    foreach (var field in candidate.InputLayoutFields)
                    {
                        if (field.SemanticName == "POSITION" && field.SemanticIndex == 0)
                        {
                            vbIndex = bufferIndex;
                            positionField = field;
                            hasPosition = true;
                            break;
                        }
                    }
                    if (hasPosition)
                    {
                        break;
                    }
                }
                if (hasPosition && vbIndex >= 0 && mesh.VBIB.IndexBuffers.Count > 0)
                {
                    var positions = VBIB.GetVector3AttributeArray(mesh.VBIB.VertexBuffers[vbIndex], positionField);
                    var indexBuffer = mesh.VBIB.IndexBuffers[0];
                    var indices = GltfModelExporter.ReadIndices(indexBuffer, 0, (int)indexBuffer.ElementCount, 0);
                    if (positions.Length > 0 && indices.Length >= 3 && TryBounds(positions, out var min, out var max))
                    {
                        result.Add(new MeshGeometry
                        {
                            Positions = positions,
                            Indices = indices,
                            Min = min,
                            Max = max,
                        });
                    }
                }
            }
            catch (Exception)
            {
                // Резервный разбор не удался: модель просто пропускается.
            }
        }
        return result;
    }

    private static bool TryBounds(Vector3[] positions, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        foreach (var position in positions)
        {
            if (!IsFinite(position))
            {
                continue;
            }
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }
        return min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z;
    }

    private static void IncludeBounds(Vector3 a, Vector3 b, Matrix4x4 matrix, ref Vector3 min, ref Vector3 max)
    {
        for (var x = 0; x < 2; x++)
        {
            for (var y = 0; y < 2; y++)
            {
                for (var z = 0; z < 2; z++)
                {
                    var corner = new Vector3(
                        x == 0 ? a.X : b.X,
                        y == 0 ? a.Y : b.Y,
                        z == 0 ? a.Z : b.Z);
                    var world = Vector3.Transform(corner, matrix);
                    if (!IsFinite(world))
                    {
                        continue;
                    }
                    min = Vector3.Min(min, world);
                    max = Vector3.Max(max, world);
                }
            }
        }
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static SKColor DepthColor(float value)
    {
        var hue = 220f - 220f * Math.Clamp(value, 0f, 1f);
        return SKColor.FromHsv(hue, 70f, 95f, 210);
    }
}
