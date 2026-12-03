using Coanda.Core;
using Coanda.Core.Registry;
using Coanda.Daemon.Store;
using Coanda.Daemon.Windows;
using Coanda.Modules.Software;
using Fisher;

namespace Coanda.Tests.Daemon.Windows;

/// <summary>
/// Attaching a project's window and showing it, over a store with no daemon: open to people only, refused for
/// a project the node does not hold, replacing the window attached before, and held in the node tenant.
/// </summary>
public sealed class WindowServiceTests : IAsyncLifetime
{
    private const string Alpha = "alpha";
    private static readonly string Address = Socket("window");
    private const string Token = "window-token-9e2a";
    private static readonly DateTimeOffset Start = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly TemporaryHome temp = new();
    private readonly Attention.AttentionListTests.Clock clock = new();
    private IDocumentStore store = null!;
    private WindowService windows = null!;

    public async Task InitializeAsync()
    {
        store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        await RegisteredProjects.AddAsync(store, Alpha, None);
        windows = new WindowService(store, clock);
    }

    public async Task DisposeAsync()
    {
        await store.DisposeAsync();
        temp.Dispose();
    }

    public static TheoryData<Principal> NotPeople() =>
    [
        Principal.ForSession(new SessionBinding(Alpha, Ids.New(), Ids.New())),
        Principal.ForModule(SoftwareSteps.Module),
        new Principal("deliver-to-window", Role.Agent),
    ];

    [Fact]
    public async Task An_attach_replaces_the_window_before_and_says_when_that_one_was_attached()
    {
        WindowAttachment first = await windows.AttachAsync(Principal.LocalOwner, Alpha, Address, Token, None);
        Assert.Equal(new WindowAttachment(Alpha, Start, null), first);

        clock.Now = Start.AddHours(1);
        WindowAttachment second = await windows.AttachAsync(new Principal("member", Role.Member), Alpha, Socket("other"), "other-token", None);
        Assert.Equal(new WindowAttachment(Alpha, Start.AddHours(1), Start), second);

        Assert.Equal(new WindowState(Alpha, Start.AddHours(1), null, null, null), await windows.ShowAsync(Principal.LocalOwner, Alpha, None));
        AttachedWindow held = await HeldAsync();
        Assert.Equal(Socket("other"), held.Address);
        Assert.Equal("other-token", held.Token);
    }

    [Theory]
    [MemberData(nameof(NotPeople))]
    public async Task Attaching_and_showing_are_refused_by_the_role_check_for_anyone_but_a_person_and_leave_the_window_attached(Principal principal)
    {
        await windows.AttachAsync(Principal.LocalOwner, Alpha, Address, Token, None);

        DomainException attach = await Assert.ThrowsAsync<DomainException>(() => windows.AttachAsync(principal, Alpha, Socket("steered"), "steered", None));
        Assert.Equal($"'window.attach' is not open to the {principal.Role} role.", attach.Message);
        DomainException show = await Assert.ThrowsAsync<DomainException>(() => windows.ShowAsync(principal, Alpha, None));
        Assert.Equal($"'window.show' is not open to the {principal.Role} role.", show.Message);

        AttachedWindow held = await HeldAsync();
        Assert.Equal(Address, held.Address);
        Assert.Equal(Token, held.Token);
        Assert.Equal(Start, held.AttachedAt);
    }

    [Fact]
    public async Task A_project_the_node_does_not_hold_is_refused_naming_it()
    {
        DomainException attach = await Assert.ThrowsAsync<DomainException>(() => windows.AttachAsync(Principal.LocalOwner, "gamma", Address, Token, None));
        Assert.StartsWith("Project 'gamma' is not registered", attach.Message, StringComparison.Ordinal);
        DomainException show = await Assert.ThrowsAsync<DomainException>(() => windows.ShowAsync(Principal.LocalOwner, "gamma", None));
        Assert.StartsWith("Project 'gamma' is not registered", show.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Unaddressable() =>
        new() { { "relative/window.sock", Token }, { Address, " " } };

    [Theory]
    [MemberData(nameof(Unaddressable))]
    public async Task An_inbox_a_send_cannot_address_is_refused_without_naming_it(string address, string token)
    {
        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => windows.AttachAsync(Principal.LocalOwner, Alpha, address, token, None));
        Assert.DoesNotContain(address, refused.Message, StringComparison.Ordinal);
        Assert.Contains("nothing was attached", refused.Message, StringComparison.Ordinal);
        Assert.Equal(new WindowState(Alpha, null, null, null, null), await windows.ShowAsync(Principal.LocalOwner, Alpha, None));
    }

    [Fact]
    public async Task The_window_is_held_only_in_the_node_tenant()
    {
        await windows.AttachAsync(Principal.LocalOwner, Alpha, Address, Token, None);

        Assert.All(StoredText.OutsideNodeTenant(temp.Home.DatabasePath), text =>
        {
            Assert.DoesNotContain(Address, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Token, text, StringComparison.Ordinal);
        });
        Assert.Equal(Token, (await HeldAsync()).Token);
    }

    private static string Socket(string name) => Path.Combine(Path.GetTempPath(), "cc-socks", $"{name}.sock");

    private async Task<AttachedWindow> HeldAsync()
    {
        await using IQuerySession session = store.QuerySession(Tenants.Node);
        return await session.LoadAsync<AttachedWindow>(Alpha, None) ?? throw new InvalidOperationException("No window is held.");
    }
}
