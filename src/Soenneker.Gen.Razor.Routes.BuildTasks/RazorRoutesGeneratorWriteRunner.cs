using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Soenneker.Gen.Razor.Routes.BuildTasks.Abstract;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.File.Abstract;

namespace Soenneker.Gen.Razor.Routes.BuildTasks;

/// <inheritdoc cref="IRazorRoutesGeneratorWriteRunner" />
public sealed partial class RazorRoutesGeneratorWriteRunner : IRazorRoutesGeneratorWriteRunner
{
    [GeneratedRegex(@"^\s*@page\s+""[^""]+""", RegexOptions.Multiline)]
    private static partial Regex PageRegex();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorCommentRegex();

    private readonly IFileUtil _fileUtil;
    private readonly IDirectoryUtil _directoryUtil;

    public RazorRoutesGeneratorWriteRunner(IFileUtil fileUtil, IDirectoryUtil directoryUtil)
    {
        _fileUtil = fileUtil;
        _directoryUtil = directoryUtil;
    }

    public async ValueTask<int> Run(string[] args, CancellationToken cancellationToken)
    {
        Dictionary<string, string> map = ParseArgs(args);
        if (!map.TryGetValue("--projectDir", out string? projectDir) || string.IsNullOrWhiteSpace(projectDir))
            return Fail("Missing required --projectDir");

        projectDir = Path.GetFullPath(projectDir.Trim().Trim('"'));

        string blazorAppDir = GetFullPath(GetOptional(map, "--blazorAppDir") ?? projectDir, projectDir);
        string outputPath = GetFullPath(GetOptional(map, "--outputPath") ?? "routes.txt", projectDir);
        bool includeDynamicRoutes = TryParseBoolean(GetOptional(map, "--includeDynamicRoutes"), defaultValue: true);

        if (!await _directoryUtil.Exists(blazorAppDir, cancellationToken))
            return Fail($"Blazor app directory not found: {blazorAppDir}");

        try
        {
            List<string> routes = await DiscoverRoutes(blazorAppDir, includeDynamicRoutes, cancellationToken);
            await WriteRoutes(outputPath, routes, cancellationToken);
            Console.WriteLine($"Generated Razor routes with {routes.Count} route(s) at {outputPath}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return Fail($"Failed to generate Razor routes: {e.Message}");
        }

        return 0;
    }

    private async ValueTask<List<string>> DiscoverRoutes(string blazorAppDir, bool includeDynamicRoutes, CancellationToken cancellationToken)
    {
        var routes = new HashSet<string>(StringComparer.Ordinal);

        await Parallel.ForEachAsync(EnumerateRazorFiles(blazorAppDir), new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8),
            CancellationToken = cancellationToken
        }, async (file, token) =>
        {
            string content = await _fileUtil.Read(file, log: false, token);
            if (content.Contains("@*", StringComparison.Ordinal))
                content = RazorCommentRegex().Replace(content, string.Empty);
            if (!content.Contains("@page", StringComparison.Ordinal))
                return;
            foreach (ValueMatch match in PageRegex().EnumerateMatches(content))
            {
                ReadOnlySpan<char> directive = content.AsSpan(match.Index, match.Length);
                ReadOnlySpan<char> route = directive[(directive.IndexOf('"') + 1)..^1].Trim();
                if (!route.IsEmpty && (includeDynamicRoutes || !route.ContainsAny('{', '*')))
                {
                    lock (routes)
                        routes.GetAlternateLookup<ReadOnlySpan<char>>().Add(route);
                }
            }
        });

        var result = new List<string>(routes);
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static IEnumerable<string> EnumerateRazorFiles(string directory)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 };
        return new FileSystemEnumerable<string>(directory, static (ref FileSystemEntry entry) => entry.ToFullPath(), options)
        {
            ShouldRecursePredicate = static (ref FileSystemEntry entry) => !IsExcludedDirectoryName(entry.FileName),
            ShouldIncludePredicate = static (ref FileSystemEntry entry) =>
                !entry.IsDirectory && FileSystemName.MatchesWin32Expression("*.razor", entry.FileName, OperatingSystem.IsWindows())
        };
    }

    private async ValueTask WriteRoutes(string outputPath, List<string> routes, CancellationToken cancellationToken)
    {
        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
            await _directoryUtil.Create(outputDirectory, log: false, cancellationToken);

        int size = checked(routes.Count * Environment.NewLine.Length);
        foreach (string route in routes)
            size = checked(size + Encoding.UTF8.GetByteCount(route));

        byte[] bytes = GC.AllocateUninitializedArray<byte>(size);
        int offset = 0;
        foreach (string route in routes)
        {
            offset += Encoding.UTF8.GetBytes(route, bytes.AsSpan(offset));
            offset += Encoding.UTF8.GetBytes(Environment.NewLine, bytes.AsSpan(offset));
        }

        if (await _fileUtil.Exists(outputPath, cancellationToken))
        {
            byte[] existing = await _fileUtil.ReadToBytes(outputPath, log: false, cancellationToken);
            if (existing.AsSpan().SequenceEqual(bytes))
                return;
        }

        await _fileUtil.WriteAtomically(outputPath, bytes, log: false, cancellationToken);
    }

    private static string GetFullPath(string path, string basePath)
    {
        path = path.Trim().Trim('"');
        return Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(basePath, path));
    }

    private static bool IsExcludedDirectoryName(ReadOnlySpan<char> name)
    {
        return name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
               name.Equals(".git", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetOptional(IReadOnlyDictionary<string, string> map, string key)
    {
        return map.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim().Trim('"') : null;
    }

    private static bool TryParseBoolean(string? value, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;

        value = value.Trim().Trim('"');
        return bool.TryParse(value, out bool result) ? result : defaultValue;
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var map = new Dictionary<string, string>(args.Length / 2, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                map[args[i]] = args[i + 1];
                i++;
            }
        }
        return map;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
