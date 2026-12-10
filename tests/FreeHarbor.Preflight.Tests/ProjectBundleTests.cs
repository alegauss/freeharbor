using System.IO.Compression;
using System.Text.Json.Nodes;
using FreeHarbor.Core.Api;
using FreeHarbor.Core.Bundles;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>A compose project as one file another machine starts (DD369).</summary>
public sealed class ProjectBundleTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"freeharbor-bundle-test-{Guid.NewGuid():N}");

    public ProjectBundleTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // What `compose config --format json` writes for a project with one built and one pulled
    // service, a bind mount, an env_file and a named volume; the raw read keeps ${TAG}.
    private const string Resolved = """
        {
          "name": "shop",
          "services": {
            "api": {
              "build": { "context": "D:\\shop\\api", "dockerfile": "Dockerfile" },
              "env_file": [ { "path": "D:\\shop\\api.env", "required": true } ],
              "volumes": [ { "type": "bind", "source": "D:\\shop\\data", "target": "/data" } ]
            },
            "db": {
              "image": "postgres:16",
              "volumes": [ { "type": "volume", "source": "pgdata", "target": "/var/lib/postgresql/data" } ]
            }
          },
          "volumes": { "pgdata": { "name": "shop_pgdata" } }
        }
        """;

    private const string Raw = """
        {
          "name": "shop",
          "services": {
            "api": {
              "build": { "context": "D:\\shop\\api", "dockerfile": "Dockerfile" },
              "pull_policy": "build",
              "environment": { "TOKEN": "${TOKEN}" },
              "volumes": [ { "type": "volume", "source": "${DIR}/data", "target": "/data" } ]
            },
            "db": { "image": "postgres:${PG:-16}" }
          },
          "volumes": { "pgdata": { "name": "shop_pgdata" } }
        }
        """;

    private static BundlePlan Plan(Func<string, bool>? hasImage = null) =>
        ProjectBundle.PlanFrom(Resolved, Raw + "\nWARN[0000] a warning on stderr", hasImage ?? (_ => true), null);

    [Fact]
    public void A_built_service_carries_its_compose_tag_and_a_pulled_one_its_image()
    {
        var plan = Plan();

        Assert.Equal("shop", plan.Manifest.Project);
        Assert.Equal(
            [new BundleService("api", "shop-api", true), new BundleService("db", "postgres:16", false)],
            plan.Manifest.Services);
    }

    [Fact]
    public void The_bundled_file_names_the_image_where_the_project_built_and_keeps_its_variables()
    {
        var compose = JsonNode.Parse(Plan().Compose)!;

        Assert.Null(compose["services"]!["api"]!["build"]);
        Assert.Null(compose["services"]!["api"]!["pull_policy"]);
        Assert.Equal("shop-api", compose["services"]!["api"]!["image"]!.GetValue<string>());
        Assert.Equal("${TOKEN}", compose["services"]!["api"]!["environment"]!["TOKEN"]!.GetValue<string>());
        Assert.Equal("postgres:${PG:-16}", compose["services"]!["db"]!["image"]!.GetValue<string>());
    }

    [Fact]
    public void Mounts_are_written_as_compose_resolved_them_since_an_uninterpolated_source_reads_as_a_volume()
    {
        var mount = JsonNode.Parse(Plan().Compose)!["services"]!["api"]!["volumes"]![0]!;

        Assert.Equal("bind", mount["type"]!.GetValue<string>());
        Assert.Equal(@"D:\shop\data", mount["source"]!.GetValue<string>());
    }

    [Fact]
    public void What_is_not_carried_is_named()
    {
        var leftOut = Plan().Manifest.LeftOut;

        Assert.Contains(leftOut, line => line.Contains(@"D:\shop\data", StringComparison.Ordinal));
        Assert.Contains(leftOut, line => line.Contains(@"D:\shop\api.env", StringComparison.Ordinal));
        Assert.Contains(leftOut, line => line.Contains("volume pgdata", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_image_the_engine_does_not_hold_refuses_the_export()
    {
        var plan = Plan(image => image != "shop-api");

        Assert.Equal(["shop-api"], plan.Missing);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProjectBundle.WriteAsync(
            plan, false, Path.Combine(_folder, "shop.zip"), (_, _, _) => Task.CompletedTask, default));
    }

    [Fact]
    public async Task A_bundle_round_trips_and_carries_env_only_when_ticked()
    {
        var env = Path.Combine(_folder, ".env");
        await File.WriteAllTextAsync(env, "TOKEN=secret");
        var plan = ProjectBundle.PlanFrom(Resolved, Raw, _ => true, env);
        var bundle = Path.Combine(_folder, "shop.zip");
        IReadOnlyList<string>? saved = null;

        await ProjectBundle.WriteAsync(plan, withEnv: false, bundle, async (names, file, _) =>
        {
            saved = names;
            await File.WriteAllTextAsync(file, "tar bytes");
        }, default);

        Assert.Equal(["shop-api", "postgres:16"], saved);
        using (var zip = ZipFile.OpenRead(bundle))
        {
            Assert.Null(zip.GetEntry(ProjectBundle.EnvEntry));
            Assert.NotNull(zip.GetEntry(ProjectBundle.ImagesEntry));
        }

        var manifest = ProjectBundle.ReadManifest(bundle);
        Assert.False(manifest.Env);
        Assert.Contains(manifest.LeftOut, line => line.Contains(".env", StringComparison.Ordinal));

        var target = Path.Combine(_folder, "unpacked");
        string? loadedFrom = null;
        var (read, _) = await ProjectBundle.ImportAsync(bundle, target, async (file, _) =>
        {
            loadedFrom = await File.ReadAllTextAsync(file);
            return new ImagesLoaded(["shop-api", "postgres:16"], [], []);
        }, default);

        Assert.Equal("shop", read.Project);
        Assert.Equal("tar bytes", loadedFrom);
        Assert.True(File.Exists(Path.Combine(target, ProjectBundle.ComposeEntry)));
        Assert.False(File.Exists(Path.Combine(target, ProjectBundle.EnvEntry)));
    }

    [Fact]
    public async Task A_ticked_env_travels_with_the_bundle()
    {
        var env = Path.Combine(_folder, ".env");
        await File.WriteAllTextAsync(env, "TOKEN=secret");
        var bundle = Path.Combine(_folder, "shop.zip");

        await ProjectBundle.WriteAsync(
            ProjectBundle.PlanFrom(Resolved, Raw, _ => true, env), withEnv: true, bundle,
            (_, file, _) => File.WriteAllTextAsync(file, "tar"), default);
        var target = Path.Combine(_folder, "unpacked");
        await ProjectBundle.ImportAsync(
            bundle, target, (_, _) => Task.FromResult(new ImagesLoaded([], [], [])), default);

        Assert.Equal("TOKEN=secret", await File.ReadAllTextAsync(Path.Combine(target, ".env")));
    }

    [Fact]
    public void A_zip_that_is_not_a_bundle_says_so()
    {
        var file = Path.Combine(_folder, "other.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            zip.CreateEntry("readme.txt");
        }

        var refused = Assert.Throws<InvalidDataException>(() => ProjectBundle.ReadManifest(file));
        Assert.Contains("not a project bundle", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nginx", true)]
    [InlineData("docker.io/library/nginx:latest", true)]
    [InlineData("ghcr.io/acme/web@sha256:abc", true)]
    [InlineData("localhost:5000/tool", true)]
    [InlineData("nginx:1.27", false)]
    public void The_engine_s_holdings_are_read_as_the_engine_resolves_a_name(string reference, bool held)
    {
        var holds = ProjectBundle.Holder(
        [
            new ImageSummary { Id = "sha256:1", RepoTags = ["nginx:latest", "localhost:5000/tool:latest"] },
            new ImageSummary { Id = "sha256:2", RepoTags = [], RepoDigests = ["ghcr.io/acme/web@sha256:abc"] },
        ]);

        Assert.Equal(held, holds(reference));
    }

    [Fact]
    public void The_export_question_names_each_service_and_what_stays_behind()
    {
        var question = FreeHarbor.Tray.Ui.BundleWords.ExportQuestion(Plan());

        Assert.Contains("api, built here, as shop-api", question, StringComparison.Ordinal);
        Assert.Contains("db, postgres:16", question, StringComparison.Ordinal);
        Assert.Contains("Not carried:", question, StringComparison.Ordinal);
    }

    [Fact]
    public void A_start_that_failed_says_compose_s_last_line() =>
        Assert.Equal(
            "shop did not start: Error response from daemon: port is already allocated",
            FreeHarbor.Tray.Ui.BundleWords.Started(
                "shop", false, " Container shop-db-1  Creating\nError response from daemon: port is already allocated\n"));

    [Fact]
    public void Start_is_compose_up_on_the_bundled_file() =>
        Assert.Equal(
            ["compose", "-f", Path.Combine(@"D:\shop", "compose.yaml"), "up", "-d"],
            ProjectBundle.StartArguments(@"D:\shop"));
}
