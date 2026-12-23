using Soenneker.Utils.Path;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.MemoryStream;
using Microsoft.Extensions.Logging.Abstractions;
using Soenneker.Utils.File.Abstract;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace Soenneker.Gen.Razor.Routes.Tests;

public sealed class NativeExecutableTests
{
    private static readonly IDirectoryUtil _directories = new Soenneker.Utils.Directory.DirectoryUtil(new PathUtil(), NullLogger<Soenneker.Utils.Directory.DirectoryUtil>.Instance);

    private static readonly IFileUtil _files = new Soenneker.Utils.File.FileUtil(NullLogger<Soenneker.Utils.File.FileUtil>.Instance, new MemoryStreamUtil());

    [Test]
    public async Task Native_executable_generates_expected_output(CancellationToken cancellationToken)
    {
        string? executable = Environment.GetEnvironmentVariable("RAZOR_NATIVE_TOOL");
        if (string.IsNullOrEmpty(executable)) { TUnit.Core.Skip.Test("Set RAZOR_NATIVE_TOOL to run native integration tests."); return; }
        string directory = Path.Combine(Path.GetTempPath(), "razor native " + Guid.NewGuid().ToString("N"));
        await _directories.Create(directory, cancellationToken: cancellationToken);
        try
        {
            async Task Run(string[] arguments)
            {
                var start = new ProcessStartInfo(executable) { UseShellExecute = false };
                foreach (string argument in arguments) start.ArgumentList.Add(argument);
                using var process = Process.Start(start) ?? throw new Exception("Native tool could not start.");
                await process.WaitForExitAsync(cancellationToken: cancellationToken);
                if (process.ExitCode != 0) throw new Exception("Native tool failed: " + process.ExitCode);
            }
            await _files.Write(Path.Combine(directory, "Home.razor"), "@page \"/\"\n@page \"/about\"", cancellationToken: cancellationToken);
            await _files.Write(Path.Combine(directory, "Dynamic.razor"), "@page \"/items/{id:int}\"", cancellationToken: cancellationToken);
            string output = Path.Combine(directory, "routes.txt");
            string[] arguments = ["--projectDir", directory, "--outputPath", output, "--includeDynamicRoutes", "false"];
            await Run(arguments);
            string[] routes = await File.ReadAllLinesAsync(output, cancellationToken: cancellationToken);
            if (!routes.SequenceEqual(new[] { "/", "/about" })) throw new Exception("Unexpected native routes: " + string.Join(",", routes));
            string original = await _files.Read(output, cancellationToken: cancellationToken);
            await Run(arguments);
            if (await _files.Read(output, cancellationToken: cancellationToken) != original) throw new Exception("Native routes are not deterministic.");
            arguments[^1] = "true";
            await Run(arguments);
            if (!(await File.ReadAllLinesAsync(output, cancellationToken: cancellationToken)).Contains("/items/{id:int}")) throw new Exception("Dynamic route was omitted.");
        }
        finally { await _directories.Delete(directory); }
    }
}
