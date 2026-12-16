using Protostar.Cli.Auth;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// How setup finds checkouts already on a machine (cli#256): where it looks, how deep, and which it keeps. Checkouts are folders
/// with a <c>.git</c> entry; git itself and the registry are faked.
/// </summary>
public sealed class CheckoutFinderTests : IDisposable
{
    private static readonly Uri Registry = new("https://registry.test");

    private readonly string _root = Directory.CreateTempSubdirectory("pstar-checkouts-").FullName;
    private readonly Projects _projects = new();
    private SessionLookup _session = SessionLookups.Of(new StoredToken { Registry = Registry.ToString(), AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) });

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Checkout(string relative, bool worktree = false)
    {
        var folder = Path.Combine(_root, relative);
        Directory.CreateDirectory(folder);
        if (worktree)
            File.WriteAllText(Path.Combine(folder, ".git"), "gitdir: elsewhere");
        else
            Directory.CreateDirectory(Path.Combine(folder, ".git"));
        return folder;
    }

    private Task<CheckoutSearch> Find(string? start = null, params string[] roots) =>
        new CheckoutFinder(new Tokens(() => _session), new Facts(), _projects, new Machine())
            .FindAsync(Registry, roots.Length == 0 ? [_root] : roots, start, CancellationToken.None);

    [Fact]
    public async Task Checkouts_two_levels_down_are_found_and_deeper_ones_are_not()
    {
        var near = Checkout("acme-web");
        var grouped = Checkout(Path.Combine("work", "acme-api"));
        Checkout(Path.Combine("deep", "er", "acme-old"));

        var search = await Find();

        Assert.Equal([near, grouped], search.Found.Select(f => f.Directory));
        Assert.Equal(["acme-web", "acme-api"], search.Found.Select(f => f.ProjectName));
        Assert.Equal([_root], search.Roots);
        Assert.Null(search.Error);
    }

    // cli#346: the scan never walks a big tree. Hidden folders and node_modules are passed over, and nothing below a checkout is looked in.
    [Fact]
    public async Task Hidden_folders_node_modules_and_folders_inside_a_checkout_are_not_looked_in()
    {
        var found = Checkout("acme-web");
        Checkout(Path.Combine("acme-web", "vendor-repo"));
        Checkout(Path.Combine(".cache", "acme-old"));
        Checkout(Path.Combine("node_modules", "left-pad"));

        var search = await Find();

        Assert.Equal([found], search.Found.Select(f => f.Directory));
        Assert.Equal([found], CheckoutScan.Under(_root, CheckoutFinder.Depth));
    }

    [Fact]
    public async Task Below_a_folder_above_the_checkouts_both_are_found_and_in_a_checkout_nothing_is_looked_for()
    {
        var web = Checkout("acme-web");
        var api = Checkout("acme-api");
        var finder = new CheckoutFinder(new Tokens(() => _session), new Facts(), _projects, new Machine());

        var below = await finder.FindBelowAsync(Registry, _root, CancellationToken.None);
        var inside = await finder.FindBelowAsync(Registry, web, CancellationToken.None);

        Assert.Equal([api, web], below!.Found.Select(f => f.Directory));
        Assert.Null(inside);
    }

    [Fact]
    public async Task A_worktree_counts_and_a_repo_the_registry_does_not_know_is_left_out()
    {
        var worktree = Checkout("acme-web-feature", worktree: true);
        Checkout("dotfiles");

        var search = await Find();

        Assert.Equal([worktree], search.Found.Select(f => f.Directory));
    }

    [Fact]
    public async Task The_checkout_setup_runs_in_is_left_out_as_it_already_gets_everything()
    {
        var here = Checkout("acme-web");
        var other = Checkout("acme-api");

        var search = await Find(start: here);

        Assert.Equal([other], search.Found.Select(f => f.Directory));
        // Setup's plan still lists what it writes there (cli#344).
        Assert.Equal(new FoundCheckout(here, search.Start!.ProjectId, "acme-web"), search.Start);
    }

    [Fact]
    public async Task The_checkout_setup_runs_in_is_named_even_with_no_other_checkout_around_it()
    {
        var here = Checkout("acme-web");

        var search = await Find(here, here);

        Assert.Empty(search.Found);
        Assert.Equal(here, search.Start?.Directory);
    }

    [Fact]
    public async Task A_start_folder_outside_any_checkout_names_none_and_asks_nothing()
    {
        Directory.CreateDirectory(Path.Combine(_root, "notes"));

        var search = await Find(start: _root);

        Assert.Null(search.Start);
        Assert.Equal(0, _projects.Calls);
    }

    [Fact]
    public async Task No_checkouts_asks_the_registry_nothing()
    {
        Directory.CreateDirectory(Path.Combine(_root, "notes"));

        var search = await Find();

        Assert.Empty(search.Found);
        Assert.Equal(0, _projects.Calls);
    }

    [Fact]
    public async Task A_registry_that_does_not_answer_is_reported()
    {
        Checkout("acme-web");
        _projects.Down = true;

        var search = await Find();

        Assert.Equal("registry down", search.Error);
    }

    [Fact]
    public async Task Without_a_session_nothing_is_found_and_it_says_why()
    {
        Checkout("acme-web");
        _session = new SessionLookup(SessionState.None, null);

        var search = await Find();

        Assert.Empty(search.Found);
        Assert.NotNull(search.Error);
    }

    [Fact]
    public void A_path_is_held_by_a_checkout_only_when_it_is_inside_it()
    {
        var checkout = Path.Combine(_root, "acme-web");

        Assert.True(CheckoutScan.Holds(checkout, Path.Combine(checkout, ".claude", "skills", "deploy")));
        Assert.False(CheckoutScan.Holds(checkout, checkout));
        Assert.False(CheckoutScan.Holds(checkout, checkout + "-old"));
        Assert.False(CheckoutScan.Holds(checkout, Path.Combine(_root, "acme-api", ".claude")));
    }

    [Fact]
    public void On_Windows_a_held_path_may_use_either_separator_and_another_case()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.True(CheckoutScan.Holds(@"C:\Repos\acme-web", "c:/repos/ACME-WEB/.claude/skills/deploy"));
    }

    // A folder with .git is a checkout whose top folder is itself.
    private sealed class Facts : IProjectFactsResolver
    {
        public ProjectFacts Resolve(string workingDirectory) =>
            Directory.Exists(Path.Combine(workingDirectory, ".git")) || File.Exists(Path.Combine(workingDirectory, ".git"))
                ? new ProjectFacts(workingDirectory, workingDirectory, true, false, "c1", ["c1"], "main", [], workingDirectory, workingDirectory, "")
                : ProjectFacts.NotGit(workingDirectory, workingDirectory);
    }

    // The registry knows every repo whose folder starts with "acme-", by that name.
    private sealed class Projects : IProjectApi
    {
        public int Calls { get; private set; }
        public bool Down { get; set; }

        public Task<ApiResult<RemoteProject>> ResolveProjectAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken)
        {
            Calls++;
            if (Down)
                return Task.FromResult(ApiResult<RemoteProject>.Fail("registry down"));
            var name = Path.GetFileName(facts.Directory).Replace("-feature", "", StringComparison.Ordinal);
            return Task.FromResult(ApiResult<RemoteProject>.Success(name.StartsWith("acme-", StringComparison.Ordinal)
                ? new RemoteProject { ProjectId = Guid.NewGuid(), Name = name }
                : new RemoteProject { Name = name }));
        }

        public Task<ApiResult<ProjectLinkChange>> LinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, string project, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectLinkChange>> UnlinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<RemoteProjectListing>>> ListProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectRename>> RenameProjectAsync(Uri registry, string accessToken, string project, string name, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Tokens(Func<SessionLookup> session) : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(session());
    }

    private sealed class Machine : IMachineIdentity
    {
        public MachineInfo Get() => new(Guid.Parse("11111111-2222-3333-4444-555555555555"), "test", "linux");

        public bool IsRegisteredWith(Uri registry) => true;

        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => throw new NotSupportedException();

        public void MarkRegistered(Uri registry)
        {
        }
    }
}
