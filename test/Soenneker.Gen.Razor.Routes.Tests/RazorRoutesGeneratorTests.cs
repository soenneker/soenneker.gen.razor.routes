using Soenneker.Utils.Path;
using Microsoft.Extensions.Logging.Abstractions;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.File.Abstract;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Soenneker.Gen.Razor.Routes.BuildTasks;
using Soenneker.Tests.Unit;
using Soenneker.Utils.Directory.Registrars;
using Soenneker.Utils.File.Registrars;

namespace Soenneker.Gen.Razor.Routes.Tests;

public sealed class RazorRoutesGeneratorTests : UnitTest
{
    private static readonly IDirectoryUtil _directories = new Soenneker.Utils.Directory.DirectoryUtil(new PathUtil(), NullLogger<Soenneker.Utils.Directory.DirectoryUtil>.Instance);

    [Test]
    public async ValueTask Generates_routes_txt_from_configured_blazor_app(CancellationToken cancellationToken)
    {
        await using ServiceProvider serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddDirectoryUtilAsSingleton()
            .AddFileUtilAsSingleton()
            .AddSingleton<RazorRoutesGeneratorWriteRunner>()
            .BuildServiceProvider();

        string tempDir = Path.Combine(Path.GetTempPath(), "soenneker-razor-routes-" + Guid.NewGuid().ToString("N"));
        string consumerDir = Path.Combine(tempDir, "consumer");
        string blazorAppDir = Path.Combine(tempDir, "client");
        string pagesDir = Path.Combine(blazorAppDir, "Components", "Pages");
        string outputPath = Path.Combine("generated", "routes.txt");
        string outputFullPath = Path.Combine(consumerDir, outputPath);

        try
        {
            await _directories.Create(consumerDir, cancellationToken: cancellationToken);
            await _directories.Create(pagesDir, cancellationToken: cancellationToken);
            await _directories.Create(Path.Combine(blazorAppDir, "obj"), cancellationToken: cancellationToken);

            await serviceProvider.GetRequiredService<IFileUtil>().Write(Path.Combine(pagesDir, "Home.razor"), """
                @page "/"
                @page "/home"
                <h1>Home</h1>
                """, cancellationToken: cancellationToken);

            await serviceProvider.GetRequiredService<IFileUtil>().Write(Path.Combine(pagesDir, "Products.razor"), """
                @page "/products/{id:int}"
                <h1>Product</h1>
                """, cancellationToken: cancellationToken);

            await serviceProvider.GetRequiredService<IFileUtil>().Write(Path.Combine(pagesDir, "Search.razor"), """
                @page "/search"
                <h1>Search</h1>
                """, cancellationToken: cancellationToken);

            await serviceProvider.GetRequiredService<IFileUtil>().Write(Path.Combine(pagesDir, "CaseVariants.razor"), """
                @page "/About"
                @page "/about"
                @*
                @page "/commented-out"
                *@
                """, cancellationToken: cancellationToken);

            await serviceProvider.GetRequiredService<IFileUtil>().Write(Path.Combine(blazorAppDir, "obj", "Generated.razor"), """
                @page "/obj-generated"
                """, cancellationToken: cancellationToken);

            var runner = serviceProvider.GetRequiredService<RazorRoutesGeneratorWriteRunner>();
            int exitCode = await runner.Run(new[]
            {
                "--projectDir", consumerDir,
                "--blazorAppDir", blazorAppDir,
                "--outputPath", outputPath
            }, cancellationToken);

            if (exitCode != 0)
                throw new InvalidOperationException($"Runner exited with {exitCode}");

            string[] routes = (await serviceProvider.GetRequiredService<IFileUtil>().ReadAsLines(outputFullPath, cancellationToken: cancellationToken)).Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
            string[] expected = { "/", "/About", "/about", "/home", "/products/{id:int}", "/search" };

            if (!routes.SequenceEqual(expected, StringComparer.Ordinal))
                throw new InvalidOperationException($"Unexpected routes:{Environment.NewLine}{string.Join(Environment.NewLine, routes)}");
        }
        finally
        {
            if (await _directories.Exists(tempDir))
                await _directories.Delete(tempDir);
        }
    }
}
