using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Playwright;

using Xunit;

using static Microsoft.Playwright.Assertions;

namespace ChessRealms.Platform.Identity.E2E.Tests;

[Collection(nameof(BrowserTestCollection))]
public sealed class GameBrowserTests(BrowserAppFixture fixture)
{
    private readonly BrowserTestSteps browserSteps = new(fixture);
    private static readonly Regex InvitationCountdown = new(@"^Expires in (?:4:[0-5][0-9]|5:00)$");

    [Fact]
    public async Task PlayersOpenACopiedLobbyLinkAcrossSignInAndPlayTheFirstMove()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext whiteContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext blackContext = await browserSteps.NewContextAsync(browser);
        await OffsetBrowserClockAsync(whiteContext, TimeSpan.FromMinutes(20));
        await OffsetBrowserClockAsync(blackContext, TimeSpan.FromMinutes(-20));
        await whiteContext.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        (IPage white, string whiteEmail) = await browserSteps.RegisterAndOpenSignInAsync(whiteContext);
        (IPage black, string blackEmail) = await browserSteps.RegisterAndOpenSignInAsync(blackContext);
        await browserSteps.SignInAsync(white, whiteEmail);

        await white.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string host = await ReadUsernameAsync(white);
        await white.GetByRole(AriaRole.Button, new() { Name = "Create private link", Exact = true }).ClickAsync();
        ILocator link = white.GetByLabel("Invitation link", new() { Exact = true });
        await Expect(link).ToHaveValueAsync(new Regex(@"/lobbies/[0-9a-f-]{36}$"));
        await Expect(white.GetByText(InvitationCountdown)).ToBeVisibleAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "Copy link", Exact = true }).ClickAsync();
        await Expect(white.GetByText("Link copied.", new() { Exact = true })).ToBeVisibleAsync();
        string copiedLink = await white.EvaluateAsync<string>("() => navigator.clipboard.readText()");
        Assert.Equal(await link.InputValueAsync(), copiedLink);

        await white.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Games", Exact = true }).ClickAsync();
        await Expect(white.GetByRole(AriaRole.Region, new() { Name = "Your games" }).GetByText(InvitationCountdown)).ToBeVisibleAsync();
        await white.GetByRole(AriaRole.Region, new() { Name = "Your games" })
            .GetByRole(AriaRole.Link).Filter(new() { HasText = "Waiting for a player" }).ClickAsync();
        await Expect(white).ToHaveURLAsync(copiedLink);

        await black.GotoAsync(copiedLink);
        string lobbyId = new Uri(copiedLink).Segments[^1];
        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "Play as guest" })).ToBeVisibleAsync();
        await Expect(black.GetByText(InvitationCountdown)).ToBeVisibleAsync();
        await black.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await Expect(black).ToHaveURLAsync(new Uri(fixture.WebOrigin, $"/login?lobbyId={lobbyId}").AbsoluteUri);
        await browserSteps.SubmitSignInAsync(black, blackEmail);
        await Expect(black).ToHaveURLAsync(copiedLink);
        await Expect(black.GetByText($"Invitation from {host}", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(black.GetByText(InvitationCountdown)).ToBeVisibleAsync();
        await Expect(white.GetByText("Waiting for a player", new() { Exact = true })).ToBeVisibleAsync();
        await black.GetByRole(AriaRole.Button, new() { Name = "Join game", Exact = true }).ClickAsync();

        await Expect(white.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync(new() { Timeout = 10000 });
        await Expect(black).ToHaveURLAsync(white.Url);
        await white.GetByRole(AriaRole.Button, new() { Name = "e2, White pawn", Exact = true }).ClickAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "e4, empty", Exact = true }).ClickAsync();
        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "e4, White pawn", Exact = true })).ToBeVisibleAsync();
        await Expect(black.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ConfirmationInAnotherTabReturnsToTheOriginalLobby(bool alreadyRegistered, bool expires)
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext hostContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext invitedContext = await browserSteps.NewContextAsync(browser);
        (IPage host, string hostEmail) = await browserSteps.RegisterAndOpenSignInAsync(hostContext);
        await browserSteps.SignInAsync(host, hostEmail);
        await host.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        await host.GetByRole(AriaRole.Button, new() { Name = "Create private link", Exact = true }).ClickAsync();
        ILocator link = host.GetByLabel("Invitation link", new() { Exact = true });
        await Expect(link).ToHaveValueAsync(new Regex(@"/lobbies/[0-9a-f-]{36}$"));
        string invitation = await link.InputValueAsync();
        string lobbyId = new Uri(invitation).Segments[^1];
        string loginPath = $"/login?lobbyId={lobbyId}";

        IPage invited = await invitedContext.NewPageAsync();
        string email;
        if (alreadyRegistered)
        {
            await invited.GotoAsync("/register");
            email = await BrowserTestSteps.RegisterAsync(invited);
            await OpenLobbySignInAsync(invited, invitation);
            await browserSteps.SubmitSignInAsync(invited, email, expectedStatus: 403);
        }
        else
        {
            await OpenLobbySignInAsync(invited, invitation);
            await invited.GetByRole(AriaRole.Link, new() { Name = "Create an account", Exact = true }).ClickAsync();
            await Expect(invited).ToHaveURLAsync(new Uri(fixture.WebOrigin, $"/register?lobbyId={lobbyId}").AbsoluteUri);
            email = await BrowserTestSteps.RegisterAsync(invited);
        }

        await Expect(invited).ToHaveURLAsync(new Uri(fixture.WebOrigin, $"/check-email?lobbyId={lobbyId}").AbsoluteUri);
        await Expect(invited.GetByRole(AriaRole.Link, new() { Name = "Back to sign in", Exact = true }))
            .ToHaveAttributeAsync("href", loginPath);

        if (expires)
        {
            await fixture.ExpireLobbyAsync(Guid.Parse(lobbyId), TestContext.Current.CancellationToken);
        }

        IPage signIn = await browserSteps.ConfirmAndOpenSignInAsync(invitedContext, email);
        await Expect(signIn).ToHaveURLAsync(new Uri(fixture.WebOrigin, loginPath).AbsoluteUri);
        await browserSteps.SubmitSignInAsync(signIn, email);
        await Expect(signIn).ToHaveURLAsync(invitation);
        if (expires)
        {
            await Expect(signIn.GetByText("Invitation expired", new() { Exact = true })).ToBeVisibleAsync();
            await Expect(signIn.GetByRole(AriaRole.Button, new() { Name = "Join game", Exact = true })).ToHaveCountAsync(0);
        }
        else
        {
            await Expect(signIn.GetByRole(AriaRole.Button, new() { Name = "Join game", Exact = true })).ToBeEnabledAsync();
        }
    }

    private static async Task OpenLobbySignInAsync(IPage page, string invitation)
    {
        await page.GotoAsync(invitation);
        await page.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Sign in", Exact = true }).ClickAsync();
    }

    [Fact]
    public async Task GuestJoinsBlitzAndKeepsTheirSeatAcrossReload()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext hostContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext guestContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext otherContext = await browserSteps.NewContextAsync(browser);
        (IPage host, string email) = await browserSteps.RegisterAndOpenSignInAsync(hostContext);
        await browserSteps.SignInAsync(host, email);
        IPage guest = await guestContext.NewPageAsync();
        IPage other = await otherContext.NewPageAsync();
        await host.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string hostUsername = await ReadUsernameAsync(host);
        await host.GetByLabel("Link time control").SelectOptionAsync("Blitz5");
        await host.GetByRole(AriaRole.Button, new() { Name = "Create private link", Exact = true }).ClickAsync();
        ILocator link = host.GetByLabel("Invitation link");
        await Expect(link).ToHaveValueAsync(new Regex(@"/lobbies/[0-9a-f-]{36}$"));
        string invite = await link.InputValueAsync();

        var subscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guest.WebSocket += (page, socket) =>
        {
            if (new Uri(socket.Url).AbsolutePath != "/api/games/live")
            {
                return;
            }
            socket.FrameReceived += (connection, frame) =>
            {
                foreach (string payload in frame.Text?.Split('\u001e', StringSplitOptions.RemoveEmptyEntries) ?? [])
                {
                    using JsonDocument message = JsonDocument.Parse(payload);
                    if (message.RootElement.TryGetProperty("type", out JsonElement type) && type.GetInt32() == 3
                        && !message.RootElement.TryGetProperty("error", out _))
                    {
                        subscribed.TrySetResult();
                    }
                }
            };
        };

        await guest.GotoAsync(invite);
        await Expect(guest.GetByText("5+0 · 5 minutes per side", new() { Exact = true })).ToBeVisibleAsync();
        await guest.GetByLabel("Display name").FillAsync("Guest Knight");
        await guest.GetByRole(AriaRole.Button, new() { Name = "Play as guest" }).ClickAsync();
        await Expect(guest).ToHaveURLAsync(new Regex(@"/guest/games/[0-9a-f-]{36}$"));
        foreach (IPage page in new[] { host, guest })
        {
            await ExpectPlayersAsync(page, hostUsername, "Guest Knight");
            ILocator playerSeats = page.Locator(".game-players dd");
            await Expect(playerSeats.Nth(0).Locator(".guest-badge")).ToHaveCountAsync(0);
            await Expect(playerSeats.Nth(1).Locator(".guest-badge")).ToHaveTextAsync("Guest");
        }
        await Expect(guest.GetByText("You play Black.", new() { Exact = true })).ToBeVisibleAsync();
        await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        string guestUrl = guest.Url;
        await other.GotoAsync(invite);
        await Expect(other.GetByText("This invitation is unavailable. Ask the host for a new link.", new() { Exact = true }))
            .ToBeVisibleAsync();
        await other.GotoAsync(guestUrl);
        await Expect(other.GetByText("This guest session is unavailable.", new() { Exact = true })).ToBeVisibleAsync();

        await host.GetByRole(AriaRole.Button, new() { Name = "e2, White pawn", Exact = true }).ClickAsync();
        await host.GetByRole(AriaRole.Button, new() { Name = "e4, empty", Exact = true }).ClickAsync();
        await Expect(guest.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync();
        await guest.ReloadAsync();
        await Expect(guest.GetByRole(AriaRole.Button, new() { Name = "e4, White pawn", Exact = true })).ToBeVisibleAsync();
        await guest.GetByRole(AriaRole.Button, new() { Name = "e7, Black pawn", Exact = true }).ClickAsync();
        await guest.GetByRole(AriaRole.Button, new() { Name = "e5, empty", Exact = true }).ClickAsync();
        await Expect(host.GetByRole(AriaRole.Button, new() { Name = "e5, Black pawn", Exact = true })).ToBeVisibleAsync();

        await guest.GotoAsync(invite);
        await Expect(guest).ToHaveURLAsync(guestUrl);
        await Expect(guest.GetByRole(AriaRole.Button, new() { Name = "e5, Black pawn", Exact = true })).ToBeVisibleAsync();

        await guestContext.ClearCookiesAsync();
        await guest.GotoAsync(invite);
        await Expect(guest.GetByText("This invitation is unavailable. Ask the host for a new link.", new() { Exact = true }))
            .ToBeVisibleAsync();
        await Expect(guest.GetByRole(AriaRole.Button, new() { Name = "Play as guest" })).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task QuickPlayMatchesTwoAccountsAndStartsBlitz()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext firstContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext secondContext = await browserSteps.NewContextAsync(browser);
        (IPage first, string firstEmail) = await browserSteps.RegisterAndOpenSignInAsync(firstContext);
        (IPage second, string secondEmail) = await browserSteps.RegisterAndOpenSignInAsync(secondContext);
        await browserSteps.SignInAsync(first, firstEmail);
        await browserSteps.SignInAsync(second, secondEmail);

        foreach (IPage page in new[] { first, second })
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Play chess", Exact = true }).ClickAsync();
        }
        string firstUsername = await ReadUsernameAsync(first);
        string secondUsername = await ReadUsernameAsync(second);
        ILocator find = first.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true });
        await find.ClickAsync();
        await Expect(first.GetByText("Looking for an opponent…", new() { Exact = true })).ToBeVisibleAsync();
        await first.GetByRole(AriaRole.Button, new() { Name = "Cancel search", Exact = true }).ClickAsync();
        await Expect(find).ToBeEnabledAsync();
        await find.ClickAsync();
        await Expect(first.GetByText("Looking for an opponent…", new() { Exact = true })).ToBeVisibleAsync();
        await first.ReloadAsync();
        await Expect(first.GetByText("Looking for an opponent…", new() { Exact = true })).ToBeVisibleAsync();

        await second.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true }).ClickAsync();
        foreach (IPage page in new[] { first, second })
        {
            await Expect(page.GetByText("Game found · Unrated 5+0", new() { Exact = true })).ToBeVisibleAsync();
            await Expect(page).ToHaveURLAsync(new Regex(@"/games$"));
        }
        await first.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();
        await Expect(first.GetByText("Waiting for opponent", new() { Exact = true })).ToBeVisibleAsync();
        await first.ReloadAsync();
        await Expect(first.GetByText("Waiting for opponent", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(first).ToHaveURLAsync(new Regex(@"/games$"));
        await second.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();
        await Expect(first).ToHaveURLAsync(new Regex(@"/games/[0-9a-f-]{36}$"));
        await Expect(second).ToHaveURLAsync(first.Url);
        await Expect(first.GetByRole(AriaRole.Group, new() { Name = "5+0 chess clocks" })).ToBeVisibleAsync();
        await Expect(second.GetByRole(AriaRole.Group, new() { Name = "5+0 chess clocks" })).ToBeVisibleAsync();
        await Expect(second.GetByText(new Regex(@"^You play (White|Black)\.$"))).ToBeVisibleAsync();
        bool secondIsWhite = await second.GetByText("You play White.", new() { Exact = true }).IsVisibleAsync();
        IPage white = secondIsWhite ? second : first;
        IPage black = secondIsWhite ? first : second;
        string whiteUsername = secondIsWhite ? secondUsername : firstUsername;
        string blackUsername = secondIsWhite ? firstUsername : secondUsername;
        await ExpectPlayersAsync(white, whiteUsername, blackUsername);
        await ExpectPlayersAsync(black, whiteUsername, blackUsername);
        await Expect(white.GetByText("You play White.", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(black.GetByText("You play Black.", new() { Exact = true })).ToBeVisibleAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "e2, White pawn", Exact = true }).ClickAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "e4, empty", Exact = true }).ClickAsync();
        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "e4, White pawn", Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task QuickPlayCooldownSurvivesReloadAndExpiresWithoutStartingASearch()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext playerContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext opponentContext = await browserSteps.NewContextAsync(browser);
        (IPage player, string playerEmail) = await browserSteps.RegisterAndOpenSignInAsync(playerContext);
        (IPage opponent, string opponentEmail) = await browserSteps.RegisterAndOpenSignInAsync(opponentContext);
        await browserSteps.SignInAsync(player, playerEmail);
        await browserSteps.SignInAsync(opponent, opponentEmail);
        await player.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        await opponent.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();

        await opponent.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true }).ClickAsync();
        ILocator find = player.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true });
        ILocator decline = player.GetByRole(AriaRole.Button, new() { Name = "Decline and leave", Exact = true });
        for (int attempt = 0; attempt < 3; attempt++)
        {
            await find.ClickAsync();
            await decline.ClickAsync();
        }
        await Expect(player.GetByText(new Regex(@"^Search available in \d+:\d{2}$"))).ToBeVisibleAsync();
        await Expect(find).ToBeDisabledAsync();

        IPage secondTab = await playerContext.NewPageAsync();
        await secondTab.Clock.InstallAsync();
        await secondTab.GotoAsync(new Uri(fixture.WebOrigin, "/games").AbsoluteUri);
        ILocator countdown = secondTab.GetByText(new Regex(@"^Search available in \d+:\d{2}$"));
        await Expect(countdown).ToBeVisibleAsync();
        string deadline = Assert.IsType<string>(await countdown.GetAttributeAsync("datetime"));
        await secondTab.ReloadAsync();
        await Expect(countdown).ToHaveAttributeAsync("datetime", deadline);
        ILocator secondFind = secondTab.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true });
        await Expect(secondFind).ToBeDisabledAsync();

        int starts = 0;
        secondTab.Request += (_, request) =>
        {
            if (request.Method == "POST" && new Uri(request.Url).AbsolutePath == "/api/quick-play")
            {
                Interlocked.Increment(ref starts);
            }
        };
        await secondTab.Clock.FastForwardAsync("01:01");
        await Expect(secondFind).ToBeEnabledAsync();
        await Expect(countdown).ToHaveCountAsync(0);
        Assert.Equal(0, Volatile.Read(ref starts));

        // A decline restores the other player's ticket. The next test uses the same queue.
        await opponent.ReloadAsync();
        await opponent.GetByRole(AriaRole.Button, new() { Name = "Cancel search", Exact = true }).ClickAsync();
        await Expect(opponent.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true })).ToBeEnabledAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuickPlayOfferSurvivesNavigationInTheOnlyTab(bool openInvitation)
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext recipientContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext opponentContext = await browserSteps.NewContextAsync(browser);
        IPage recipient = await OpenMyGamesAsync(recipientContext);
        IPage opponent = await OpenMyGamesAsync(opponentContext);
        if (openInvitation)
        {
            await using IBrowserContext senderContext = await browserSteps.NewContextAsync(browser);
            IPage sender = await OpenMyGamesAsync(senderContext);
            await SendInvitationAsync(sender, await ReadUsernameAsync(recipient));
            await Expect(sender.GetByLabel("Game link", new() { Exact = true })).ToBeVisibleAsync();
        }

        await recipient.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true }).ClickAsync();
        await Expect(recipient.GetByText("Looking for an opponent…", new() { Exact = true })).ToBeVisibleAsync();
        if (openInvitation)
        {
            await recipient.GetByRole(AriaRole.Link).Filter(new() { HasText = "Invitation received" }).ClickAsync();
            await Expect(recipient.GetByText("Invitation to play Black", new() { Exact = true })).ToBeVisibleAsync();
        }
        else
        {
            await recipient.GetByRole(AriaRole.Link, new() { Name = "Home", Exact = true }).First.ClickAsync();
            await Expect(recipient).ToHaveURLAsync(new Uri(fixture.WebOrigin, "/home").AbsoluteUri);
        }

        Assert.Single(recipientContext.Pages);
        string previousUrl = recipient.Url;
        await opponent.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true }).ClickAsync();
        ILocator offer = recipient.GetByRole(AriaRole.Region, new() { Name = "Quick Play", Exact = true });
        await Expect(offer.GetByText("Game found · Unrated 5+0", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(recipient).ToHaveURLAsync(previousUrl);
        string deadline = Assert.IsType<string>(await opponent.Locator("cr-quick-play time").GetAttributeAsync("datetime"));
        await Expect(offer.Locator("time")).ToHaveAttributeAsync("datetime", deadline);
        await opponent.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();
        await offer.GetByRole(AriaRole.Button, new() { Name = "Accept match", Exact = true }).ClickAsync();
        await Expect(opponent).ToHaveURLAsync(new Regex(@"/games/[0-9a-f-]{36}$"));
        await Expect(recipient).ToHaveURLAsync(opponent.Url);
        await Expect(recipient.GetByRole(AriaRole.Button, new() { Name = "e2, White pawn", Exact = true })).ToBeVisibleAsync();
    }

    private async Task<IPage> OpenMyGamesAsync(IBrowserContext context)
    {
        (IPage page, string email) = await browserSteps.RegisterAndOpenSignInAsync(context);
        await browserSteps.SignInAsync(page, email);
        await page.GetByRole(AriaRole.Link, new() { Name = "Play chess", Exact = true }).ClickAsync();
        return page;
    }

    [Fact]
    public async Task AnOutdatedInvitationRecoversTheRecipientsReadyCheck()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext senderContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext recipientContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext opponentContext = await browserSteps.NewContextAsync(browser);
        IPage sender = await OpenMyGamesAsync(senderContext);
        IPage recipient = await OpenMyGamesAsync(recipientContext);
        IPage opponent = await OpenMyGamesAsync(opponentContext);
        string myGames = new Uri(fixture.WebOrigin, "/games").AbsoluteUri;
        await SendInvitationAsync(sender, await ReadUsernameAsync(recipient));
        ILocator gameLink = sender.GetByLabel("Game link", new() { Exact = true });
        await Expect(gameLink).ToBeVisibleAsync();
        await recipient.GotoAsync(await gameLink.InputValueAsync());
        ILocator acceptInvitation = recipient.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true });
        await Expect(acceptInvitation).ToBeEnabledAsync();

        IPage searching = await recipientContext.NewPageAsync();
        await searching.GotoAsync(myGames);
        await searching.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true }).ClickAsync();
        await Expect(searching.GetByText("Looking for an opponent…", new() { Exact = true })).ToBeVisibleAsync();
        await opponent.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true }).ClickAsync();
        await Expect(searching.GetByText("Game found · Unrated 5+0", new() { Exact = true })).ToBeVisibleAsync();
        string deadline = Assert.IsType<string>(await searching.Locator("cr-quick-play time").GetAttributeAsync("datetime"));

        await acceptInvitation.ClickAsync();
        await Expect(recipient).ToHaveURLAsync(myGames);
        await Expect(recipient.GetByText("Game found · Unrated 5+0", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(recipient.Locator("cr-quick-play time")).ToHaveAttributeAsync("datetime", deadline);
        await Expect(recipient.GetByText("Invitation received", new() { Exact = true })).ToBeVisibleAsync();
        await recipient.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();
        await Expect(searching.GetByText("Waiting for opponent", new() { Exact = true })).ToBeVisibleAsync();
        await opponent.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();

        await Expect(opponent).ToHaveURLAsync(new Regex(@"/games/[0-9a-f-]{36}$"));
        await Expect(recipient).ToHaveURLAsync(opponent.Url);
        await Expect(searching).ToHaveURLAsync(opponent.Url);
        await Expect(sender.GetByText("Waiting for your opponent", new() { Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task AcceptingAnInvitationEndsTheSendersSearchAndBothCanOpenTheGame()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext senderContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext recipientContext = await browserSteps.NewContextAsync(browser);
        (IPage sender, string senderEmail) = await browserSteps.RegisterAndOpenSignInAsync(senderContext);
        (IPage recipient, string recipientEmail) = await browserSteps.RegisterAndOpenSignInAsync(recipientContext);
        await browserSteps.SignInAsync(sender, senderEmail);
        await browserSteps.SignInAsync(recipient, recipientEmail);
        foreach (IPage page in new[] { sender, recipient })
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Play chess", Exact = true }).ClickAsync();
        }
        string recipientName = await ReadUsernameAsync(recipient);
        await SendInvitationAsync(sender, recipientName);
        ILocator gameLink = sender.GetByLabel("Game link", new() { Exact = true });
        await Expect(gameLink).ToBeVisibleAsync();
        string invitation = await gameLink.InputValueAsync();
        await sender.GetByRole(AriaRole.Link, new() { Name = "Games", Exact = true }).ClickAsync();
        ILocator find = sender.GetByRole(AriaRole.Button, new() { Name = "Find game · 5+0", Exact = true });
        await find.ClickAsync();
        await Expect(sender.GetByText("Looking for an opponent…", new() { Exact = true })).ToBeVisibleAsync();

        await recipient.GotoAsync(invitation);
        await recipient.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();
        await Expect(recipient.GetByText("White to move", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(find).ToBeEnabledAsync();
        await Expect(sender.GetByText("Looking for an opponent…", new() { Exact = true })).ToHaveCountAsync(0);
        await sender.GetByRole(AriaRole.Button, new() { Name = "Active", Exact = true }).ClickAsync();
        await sender.GetByRole(AriaRole.Link).Filter(new() { HasText = recipientName }).ClickAsync();
        await Expect(sender).ToHaveURLAsync(recipient.Url);
        await Expect(sender.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task FinishedGameReplaysCastlingWithKeyboardAndAutoplay()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext whiteContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext blackContext = await browserSteps.NewContextAsync(browser);
        (IPage white, string whiteEmail) = await browserSteps.RegisterAndOpenSignInAsync(whiteContext);
        (IPage black, string blackEmail) = await browserSteps.RegisterAndOpenSignInAsync(blackContext);
        await browserSteps.SignInAsync(white, whiteEmail);
        await browserSteps.SignInAsync(black, blackEmail);
        await black.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string blackUsername = await ReadUsernameAsync(black);
        await white.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string whiteUsername = await ReadUsernameAsync(white);
        await SendInvitationAsync(white, blackUsername);
        ILocator invite = white.GetByLabel("Game link", new() { Exact = true });
        await Expect(invite).ToBeVisibleAsync();
        string gameUrl = await invite.InputValueAsync();
        await black.GotoAsync(gameUrl);
        await black.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();

        string[] moves = ["e2e4", "e7e5", "g1f3", "b8c6", "f1b5", "a7a6", "b5a4", "g8f6", "e1g1"];
        for (int ply = 0; ply < moves.Length; ply++)
        {
            IPage player = ply % 2 == 0 ? white : black;
            await Expect(player.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync();
            await player.Locator($"[data-square='{moves[ply][..2]}']").ClickAsync();
            await player.Locator($"[data-square='{moves[ply][2..]}']").ClickAsync();
        }

        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "g1, White king", Exact = true })).ToBeVisibleAsync();
        ILocator liveMoves = black.Locator(".move-list");
        await Expect(liveMoves.GetByText("4… Nf6", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(liveMoves.GetByText("5. O-O", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(black.Locator("[data-square=g1]")).ToHaveClassAsync(new Regex(@"\blast-move\b"));
        await black.GetByRole(AriaRole.Button, new() { Name = "Resign", Exact = true }).ClickAsync();
        await black.GetByRole(AriaRole.Button, new() { Name = "Confirm resignation", Exact = true }).ClickAsync();
        await Expect(white.GetByRole(AriaRole.Link, new() { Name = "Review game" })).ToBeVisibleAsync();
        await white.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Games", Exact = true }).ClickAsync();
        ILocator gameList = white.GetByRole(AriaRole.Region, new() { Name = "Your games" });
        await gameList.GetByRole(AriaRole.Button, new() { Name = "Finished", Exact = true }).ClickAsync();
        await gameList.GetByRole(AriaRole.Link).Filter(new() { HasText = blackUsername }).ClickAsync();
        int replayRequests = 0;
        white.Request += (_, request) =>
        {
            string path = new Uri(request.Url).AbsolutePath;
            if (path.StartsWith("/api/games/", StringComparison.Ordinal) && path.EndsWith("/replay", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref replayRequests);
            }
        };

        await white.GetByRole(AriaRole.Link, new() { Name = "Review game" }).ClickAsync();
        await Expect(white).ToHaveURLAsync(gameUrl + "/replay");
        await Expect(white.GetByText("Starting position", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "5. O-O", Exact = true })).ToBeVisibleAsync();
        Assert.Equal(1, Volatile.Read(ref replayRequests));
        int laterGameRequests = 0;
        white.Request += (_, request) =>
        {
            if (new Uri(request.Url).AbsolutePath.StartsWith("/api/games/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref laterGameRequests);
            }
        };
        ILocator beforeCastle = white.GetByRole(AriaRole.Button, new() { Name = "4… Nf6", Exact = true });
        await beforeCastle.ClickAsync();
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "e1, White king", Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "h1, White rook", Exact = true })).ToBeVisibleAsync();
        await beforeCastle.PressAsync("ArrowRight");
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "g1, White king", Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "f1, White rook", Exact = true })).ToBeVisibleAsync();
        await beforeCastle.PressAsync("ArrowLeft");
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "h1, White rook", Exact = true })).ToBeVisibleAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "Play", Exact = true }).ClickAsync();
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "g1, White king", Exact = true })).ToBeVisibleAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "Pause", Exact = true }).ClickAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "End", Exact = true }).ClickAsync();
        await Expect(white.GetByText("White wins · Resignation", new() { Exact = true })).ToBeVisibleAsync();
        Assert.Equal(0, Volatile.Read(ref laterGameRequests));

        IDownload download = await white.RunAndWaitForDownloadAsync(() =>
            white.GetByRole(AriaRole.Button, new() { Name = "Download PGN", Exact = true }).ClickAsync());
        Assert.Equal($"chessrealms-{new Uri(gameUrl).Segments[^1]}.pgn", download.SuggestedFilename);
        string pgn = await File.ReadAllTextAsync(await download.PathAsync(), TestContext.Current.CancellationToken);
        Assert.Contains($"[White \"{whiteUsername}\"]\n[Black \"{blackUsername}\"]\n[Result \"1-0\"]", pgn);
        Assert.EndsWith("1. e4 e5 2. Nf3 Nc6 3. Bb5 a6 4. Ba4 Nf6 5. O-O 1-0\n\n", pgn);
        Assert.Equal(1, Volatile.Read(ref laterGameRequests));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlayersSendAndAcceptAnInvitationByUsernameAndPlayTheFirstMove(bool timed)
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext whiteContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext blackContext = await browserSteps.NewContextAsync(browser);
        (IPage white, string whiteEmail) = await browserSteps.RegisterAndOpenSignInAsync(whiteContext);
        (IPage black, string blackEmail) = await browserSteps.RegisterAndOpenSignInAsync(blackContext);
        await browserSteps.SignInAsync(white, whiteEmail);
        await browserSteps.SignInAsync(black, blackEmail);

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TimeSpan liveTimeout = TimeSpan.FromSeconds(15);
        var subscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var missed = new TaskCompletionSource<IWebSocketRoute>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (timed)
        {
            await DropFirstMyGamesUpdateAsync(black, subscribed, missed);
        }

        await black.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string blackUsername = await ReadUsernameAsync(black);
        await Expect(black.GetByText("No pending invitations.", new() { Exact = true })).ToBeVisibleAsync();
        if (timed)
        {
            await subscribed.Task.WaitAsync(liveTimeout, cancellationToken);
        }

        await white.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string whiteUsername = await ReadUsernameAsync(white);
        if (timed)
        {
            await white.GetByLabel("Time control", new() { Exact = true }).SelectOptionAsync("Blitz5");
        }
        await SendInvitationAsync(white, blackUsername);
        await Expect(white.GetByLabel("Game link")).ToBeVisibleAsync();
        await Expect(white.GetByText(new Regex(@"^Expires in [0-5]:[0-5][0-9]$"))).ToBeVisibleAsync();

        if (timed)
        {
            IWebSocketRoute disconnected = await missed.Task.WaitAsync(liveTimeout, cancellationToken);
            await disconnected.CloseAsync();
        }

        IPage whiteList = await whiteContext.NewPageAsync();
        await whiteList.GotoAsync(new Uri(fixture.WebOrigin, "/games").AbsoluteUri);
        ILocator whiteGames = whiteList.GetByRole(AriaRole.Region, new() { Name = "Your games", Exact = true });
        await whiteGames.GetByRole(AriaRole.Button, new() { Name = "Active", Exact = true }).ClickAsync();
        await Expect(whiteGames.GetByText("No active games.", new() { Exact = true })).ToBeVisibleAsync();

        ILocator gamesList = black.GetByRole(AriaRole.Region, new() { Name = "Your games", Exact = true });
        ILocator invitation = gamesList.GetByRole(AriaRole.Link).Filter(new()
        {
            Has = black.GetByText(whiteUsername, new() { Exact = true }),
            HasText = "Invitation received"
        });
        await Expect(invitation).ToBeVisibleAsync();
        string gamePath = (await invitation.GetAttributeAsync("href"))!;
        IPage blackBoard = await blackContext.NewPageAsync();
        await blackBoard.GotoAsync(new Uri(fixture.WebOrigin, gamePath).AbsoluteUri);
        ILocator blackClocks = blackBoard.GetByRole(AriaRole.Group, new() { Name = "5+0 chess clocks" });
        if (timed)
        {
            await Expect(blackClocks.Locator("time")).ToHaveTextAsync(["5:00", "5:00"]);
        }
        await blackBoard.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();

        await Expect(gamesList.GetByText("No pending invitations.", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(whiteGames.GetByRole(AriaRole.Link).Filter(new() { HasText = blackUsername }))
            .ToHaveAttributeAsync("href", gamePath);
        await Expect(white.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync();
        if (timed)
        {
            ILocator whiteClocks = white.GetByRole(AriaRole.Group, new() { Name = "5+0 chess clocks" });
            await Expect(whiteClocks.Locator("time").First).ToHaveTextAsync(new Regex(@"^4:[0-5][0-9]$"));
            await Expect(whiteClocks.Locator("time").Last).ToHaveTextAsync("5:00");
        }
        await white.GetByRole(AriaRole.Button, new() { Name = "e2, White pawn", Exact = true }).ClickAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "e4, empty", Exact = true }).ClickAsync();
        await Expect(blackBoard.GetByRole(AriaRole.Button, new() { Name = "e4, White pawn", Exact = true })).ToBeVisibleAsync();
        await Expect(blackBoard.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync();
        if (timed)
        {
            string whiteRemaining = await blackClocks.Locator("time").First.InnerTextAsync();
            await Expect(blackClocks.Locator("time").Last).ToHaveTextAsync(new Regex(@"^4:[0-5][0-9]$"));
            await blackBoard.ReloadAsync();
            await Expect(blackClocks.Locator("time").First).ToHaveTextAsync(whiteRemaining);
            await Expect(blackClocks.Locator("time").Last).ToHaveTextAsync(new Regex(@"^4:[0-5][0-9]$"));
        }
    }

    private static Task DropFirstMyGamesUpdateAsync(IPage page, TaskCompletionSource subscribed,
        TaskCompletionSource<IWebSocketRoute> missed) =>
        page.RouteWebSocketAsync(url => new Uri(url).AbsolutePath == "/api/games/live", socket =>
        {
            IWebSocketRoute server = socket.ConnectToServer();
            server.OnMessage(frame =>
            {
                foreach (string payload in frame.Text?.Split('\u001e', StringSplitOptions.RemoveEmptyEntries) ?? [])
                {
                    using JsonDocument document = JsonDocument.Parse(payload);
                    JsonElement message = document.RootElement;
                    if (message.TryGetProperty("target", out JsonElement target)
                        && target.GetString() == "MyGamesChanged" && missed.TrySetResult(socket))
                    {
                        continue;
                    }
                    socket.Send(payload + '\u001e');
                    if (message.TryGetProperty("type", out JsonElement type) && type.GetInt32() == 3
                        && !message.TryGetProperty("error", out _))
                    {
                        subscribed.TrySetResult();
                    }
                }
            });
        });

    [Fact]
    public async Task PlayersAcceptARematchWithSwappedColorsAndPlayTheFirstMove()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext whiteContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext blackContext = await browserSteps.NewContextAsync(browser);
        await OffsetBrowserClockAsync(whiteContext, TimeSpan.FromMinutes(20));
        await OffsetBrowserClockAsync(blackContext, TimeSpan.FromMinutes(-20));
        (IPage white, string whiteEmail) = await browserSteps.RegisterAndOpenSignInAsync(whiteContext);
        (IPage black, string blackEmail) = await browserSteps.RegisterAndOpenSignInAsync(blackContext);
        await browserSteps.SignInAsync(white, whiteEmail);
        await browserSteps.SignInAsync(black, blackEmail);
        await black.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string blackUsername = await ReadUsernameAsync(black);
        await white.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string whiteUsername = await ReadUsernameAsync(white);
        await SendInvitationAsync(white, blackUsername);
        ILocator gameLink = white.GetByLabel("Game link", new() { Exact = true });
        await Expect(gameLink).ToBeVisibleAsync();
        await Expect(white.GetByText(InvitationCountdown)).ToBeVisibleAsync();
        string originalUrl = await gameLink.InputValueAsync();
        await black.GotoAsync(originalUrl);
        await Expect(black.GetByText(InvitationCountdown)).ToBeVisibleAsync();
        await black.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true }).ClickAsync();
        await ExpectPlayersAsync(white, whiteUsername, blackUsername);
        await ExpectPlayersAsync(black, whiteUsername, blackUsername);

        await white.GetByRole(AriaRole.Button, new() { Name = "Resign", Exact = true }).ClickAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "Confirm resignation", Exact = true }).ClickAsync();
        await Expect(black.GetByText("Black wins · Resignation", new() { Exact = true })).ToBeVisibleAsync();
        await white.GetByRole(AriaRole.Button, new() { Name = "Rematch", Exact = true }).ClickAsync();
        await Expect(white.GetByText("Rematch offered.", new() { Exact = true })).ToBeVisibleAsync();
        await white.ReloadAsync();
        await Expect(white.GetByText("Rematch offered.", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByText(InvitationCountdown)).ToBeVisibleAsync();
        await Expect(black.GetByText(InvitationCountdown)).ToBeVisibleAsync();
        await black.GetByRole(AriaRole.Button, new() { Name = "Accept rematch", Exact = true }).ClickAsync();

        await Expect(black.GetByText("You play White.", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByText("You play Black.", new() { Exact = true })).ToBeVisibleAsync();
        Assert.NotEqual(originalUrl, black.Url);
        await Expect(white).ToHaveURLAsync(black.Url);
        await ExpectPlayersAsync(white, blackUsername, whiteUsername);
        await ExpectPlayersAsync(black, blackUsername, whiteUsername);
        await black.GetByRole(AriaRole.Button, new() { Name = "e2, White pawn", Exact = true }).ClickAsync();
        await black.GetByRole(AriaRole.Button, new() { Name = "e4, empty", Exact = true }).ClickAsync();
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "e4, White pawn", Exact = true })).ToBeVisibleAsync();

        await white.GotoAsync(originalUrl);
        await Expect(white.GetByText("Black wins · Resignation", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByRole(AriaRole.Link, new() { Name = "Open rematch" }))
            .ToHaveAttributeAsync("href", new Uri(black.Url).AbsolutePath);
    }

    private static Task OffsetBrowserClockAsync(IBrowserContext context, TimeSpan offset) =>
        context.AddInitScriptAsync(FormattableString.Invariant($"""
            const now = Date.now.bind(Date);
            Date.now = () => now() + ({offset.TotalMilliseconds});
            """));

    [Theory]
    [InlineData(true, "Decline", "Invitation declined")]
    [InlineData(false, "Cancel invitation", "Invitation cancelled")]
    public async Task BothPlayersSeeTheClosedInvitation(bool recipientActs, string action, string outcome)
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext whiteContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext blackContext = await browserSteps.NewContextAsync(browser);
        (IPage white, string whiteEmail) = await browserSteps.RegisterAndOpenSignInAsync(whiteContext);
        (IPage black, string blackEmail) = await browserSteps.RegisterAndOpenSignInAsync(blackContext);
        await browserSteps.SignInAsync(white, whiteEmail);
        await browserSteps.SignInAsync(black, blackEmail);

        await black.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string blackUsername = await ReadUsernameAsync(black);
        await white.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        await SendInvitationAsync(white, blackUsername);
        await Expect(white.GetByLabel("Game link")).ToBeVisibleAsync();
        ILocator blackList = black.GetByRole(AriaRole.Region, new() { Name = "Your games", Exact = true });
        await blackList.GetByRole(AriaRole.Button, new() { Name = "Refresh", Exact = true }).ClickAsync();
        await blackList.GetByRole(AriaRole.Link).Filter(new() { HasText = "Invitation received" }).ClickAsync();
        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true })).ToBeEnabledAsync();
        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "Cancel invitation", Exact = true })).ToHaveCountAsync(0);
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "Decline", Exact = true })).ToHaveCountAsync(0);

        IPage actor = recipientActs ? black : white;
        await actor.GetByRole(AriaRole.Button, new() { Name = action, Exact = true }).ClickAsync();
        foreach (IPage page in new[] { white, black })
        {
            await Expect(page.GetByText(outcome, new() { Exact = true })).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Accept game", Exact = true })).ToHaveCountAsync(0);
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Decline", Exact = true })).ToHaveCountAsync(0);
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Cancel invitation", Exact = true })).ToHaveCountAsync(0);

            await page.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Games", Exact = true }).ClickAsync();
            await Expect(page.GetByText("No pending invitations.", new() { Exact = true })).ToBeVisibleAsync();
            ILocator list = page.GetByRole(AriaRole.Region, new() { Name = "Your games", Exact = true });
            await list.GetByRole(AriaRole.Button, new() { Name = "Closed invitations", Exact = true }).ClickAsync();
            await list.GetByRole(AriaRole.Link).Filter(new() { HasText = outcome }).ClickAsync();
            await Expect(page.GetByText(outcome, new() { Exact = true })).ToBeVisibleAsync();
        }
    }

    [Fact]
    public async Task PlayersSignInFromInviteAndSyncPrivateGameAcrossBrowsers()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext whiteContext = await browserSteps.NewContextAsync(browser);
        await using IBrowserContext blackContext = await browserSteps.NewContextAsync(browser, touch: true);
        (IPage white, string whiteEmail) = await browserSteps.RegisterAndOpenSignInAsync(whiteContext);
        (IPage black, string blackEmail) = await browserSteps.RegisterAndOpenSignInAsync(blackContext);
        await browserSteps.SignInAsync(white, whiteEmail);
        await browserSteps.SignInAsync(black, blackEmail);

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TimeSpan liveTimeout = TimeSpan.FromSeconds(15);
        var subscribed = new TaskCompletionSource<IWebSocketRoute>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var missedMove = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resubscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await white.RouteWebSocketAsync(url => new Uri(url).AbsolutePath == "/api/games/live", socket =>
        {
            bool reconnecting = subscribed.Task.IsCompleted;
            bool boardSubscription = false;
            IWebSocketRoute server = socket.ConnectToServer();
            socket.OnMessage(frame =>
            {
                if (frame.Text is { } text)
                {
                    boardSubscription |= text.Contains("\"target\":\"Subscribe\"", StringComparison.Ordinal);
                    server.Send(text);
                }
            });
            server.OnMessage(frame =>
            {
                foreach (string payload in frame.Text?.Split('\u001e', StringSplitOptions.RemoveEmptyEntries) ?? [])
                {
                    using JsonDocument document = JsonDocument.Parse(payload);
                    JsonElement message = document.RootElement;
                    if (!reconnecting && message.TryGetProperty("target", out JsonElement target)
                        && target.GetString() == "GameChanged")
                    {
                        long revision = message.GetProperty("arguments")[1].GetInt64();
                        if (revision == 1)
                        {
                            accepted.TrySetResult();
                        }
                        else if (revision == 3)
                        {
                            // Drop Black's move notification so White has to read after reconnecting.
                            missedMove.TrySetResult();
                            continue;
                        }
                    }

                    socket.Send(payload + '\u001e');
                    if (boardSubscription && message.TryGetProperty("type", out JsonElement type) && type.GetInt32() == 3
                        && !message.TryGetProperty("error", out _))
                    {
                        if (reconnecting)
                        {
                            resubscribed.TrySetResult();
                        }
                        else
                        {
                            subscribed.TrySetResult(socket);
                        }
                    }
                }
            });
        });

        await black.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string opponent = await ReadUsernameAsync(black);
        await black.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Home", Exact = true }).ClickAsync();
        await browserSteps.SignOutAsync(black, "Sign out", "logout");

        await white.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        await SendInvitationAsync(white, opponent);
        ILocator invite = white.GetByLabel("Game link");
        await Expect(invite).ToHaveValueAsync(new Regex(@"/games/[0-9a-f-]{36}$"));
        string gameLink = await invite.InputValueAsync();
        IWebSocketRoute whiteSocket = await subscribed.Task.WaitAsync(liveTimeout, cancellationToken);
        await black.GotoAsync(gameLink);
        string gameId = new Uri(gameLink).Segments[^1];
        await Expect(black).ToHaveURLAsync(new Uri(fixture.WebOrigin, $"/login?gameId={gameId}").AbsoluteUri);
        await browserSteps.SubmitSignInAsync(black, blackEmail);
        await Expect(black).ToHaveURLAsync(gameLink);
        ILocator gamesLink = black.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Games", Exact = true });
        ILocator gamesList = black.GetByRole(AriaRole.Region, new() { Name = "Your games", Exact = true });
        await gamesLink.ClickAsync();
        await gamesList.GetByRole(AriaRole.Link).Filter(new() { HasText = "Invitation received" }).TapAsync();
        await Expect(black).ToHaveURLAsync(gameLink);
        await black.GetByRole(AriaRole.Button, new() { Name = "Accept game" }).TapAsync();
        await accepted.Task.WaitAsync(liveTimeout, cancellationToken);
        await Expect(white.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync();
        await gamesLink.ClickAsync();
        await gamesList.GetByRole(AriaRole.Button, new() { Name = "Active", Exact = true }).TapAsync();
        await gamesList.GetByRole(AriaRole.Link).Filter(new() { HasText = "Opponent’s turn" }).TapAsync();
        await Expect(black).ToHaveURLAsync(gameLink);

        ILocator whitePawn = white.GetByRole(AriaRole.Button, new() { Name = "e2, White pawn" });
        await whitePawn.PressAsync("Enter");
        await Expect(white.Locator("[data-square=e4]")).ToHaveClassAsync(new Regex(@"\blegal\b"));
        await white.Keyboard.PressAsync("ArrowUp");
        await Expect(white.Locator("[data-square=e3]")).ToBeFocusedAsync();
        await white.Keyboard.PressAsync("ArrowUp");
        await white.Keyboard.PressAsync("Enter");
        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "e4, White pawn" })).ToBeVisibleAsync();
        await Expect(black.GetByText("Your turn", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(black.Locator(".square").First).ToHaveAttributeAsync("data-square", "h1");

        await black.GetByRole(AriaRole.Button, new() { Name = "e7, Black pawn" }).TapAsync();
        await black.GetByRole(AriaRole.Button, new() { Name = "e5, empty" }).TapAsync();
        await missedMove.Task.WaitAsync(liveTimeout, cancellationToken);
        Task<IResponse> catchUp = white.WaitForResponseAsync(response =>
        {
            Uri url = new(response.Url);
            return url.AbsolutePath == $"/api/games/{gameId}/board" &&
                url.Query.Contains("afterRevision=2", StringComparison.Ordinal) &&
                url.Query.Contains("afterPly=1", StringComparison.Ordinal) && response.Status == 200;
        });
        await whiteSocket.CloseAsync();
        await resubscribed.Task.WaitAsync(liveTimeout, cancellationToken);
        IResponse caughtUp = await catchUp;
        Assert.StartsWith("application/protobuf", caughtUp.Headers["content-type"]);
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "e5, Black pawn" })).ToBeVisibleAsync();
        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "e5, Black pawn" })).ToBeVisibleAsync();
        await Expect(white.GetByText("1. e4", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByText("1… e5", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(black.GetByText("1. e4", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(black.GetByText("1… e5", new() { Exact = true })).ToBeVisibleAsync();
        await white.ReloadAsync();
        await Expect(white.GetByRole(AriaRole.Button, new() { Name = "e5, Black pawn" })).ToBeVisibleAsync();
        await Expect(white.GetByText("1. e4", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByText("1… e5", new() { Exact = true })).ToBeVisibleAsync();

        ILocator selectedPawn = white.GetByRole(AriaRole.Button, new() { Name = "d2, White pawn" });
        ILocator offerDraw = white.GetByRole(AriaRole.Button, new() { Name = "Offer draw", Exact = true });
        await selectedPawn.ClickAsync();
        await Expect(selectedPawn).ToHaveAttributeAsync("aria-pressed", "true");
        await offerDraw.ClickAsync();
        await Expect(white.GetByText("Draw offered. Waiting for your opponent.", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(selectedPawn).ToHaveAttributeAsync("aria-pressed", "true");
        await black.GetByRole(AriaRole.Button, new() { Name = "Decline draw", Exact = true }).TapAsync();
        await Expect(offerDraw).ToBeEnabledAsync();
        await Expect(selectedPawn).ToHaveAttributeAsync("aria-pressed", "true");

        await offerDraw.ClickAsync();
        await Expect(black.GetByText("Your opponent offered a draw.", new() { Exact = true })).ToBeVisibleAsync();
        await black.GetByRole(AriaRole.Button, new() { Name = "Accept draw", Exact = true }).TapAsync();
        await Expect(black.GetByText("Draw · By agreement", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(white.GetByText("Draw · By agreement", new() { Exact = true })).ToBeVisibleAsync();
        await gamesLink.ClickAsync();
        await gamesList.GetByRole(AriaRole.Button, new() { Name = "Finished", Exact = true }).TapAsync();
        await gamesList.GetByRole(AriaRole.Link).Filter(new() { HasText = "Draw · By agreement" }).TapAsync();
        await Expect(black).ToHaveURLAsync(gameLink);
        await black.ReloadAsync();
        await Expect(black.GetByText("Draw · By agreement", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(black.GetByRole(AriaRole.Button, new() { Name = "Resign", Exact = true })).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task OpenGameAndListFollowAccountChangesInTheSameBrowser()
    {
        await using IBrowser browser = await browserSteps.LaunchBrowserAsync();
        await using IBrowserContext context = await browserSteps.NewContextAsync(browser);
        (IPage account, string blackEmail) = await browserSteps.RegisterAndOpenSignInAsync(context);
        await browserSteps.SignInAsync(account, blackEmail);
        await account.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        string blackUsername = await ReadUsernameAsync(account);

        (IPage board, string whiteEmail) = await browserSteps.RegisterAndOpenSignInAsync(context);
        await browserSteps.SignInAsync(board, whiteEmail);
        await board.GetByRole(AriaRole.Link, new() { Name = "Play chess" }).ClickAsync();
        await SendInvitationAsync(board, blackUsername);
        await Expect(board.GetByLabel("Game link")).ToBeVisibleAsync();
        string invite = board.Url;
        string inviteLogin = $"/login?gameId={new Uri(invite).Segments[^1]}";
        IPage list = await context.NewPageAsync();
        await list.GotoAsync("/games");
        await Expect(list.GetByText("Waiting for acceptance", new() { Exact = true })).ToBeVisibleAsync();

        await account.BringToFrontAsync();
        await account.GotoAsync("/login");
        await browserSteps.SignInAsync(account, blackEmail);
        await Expect(board.GetByText("You play Black.", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(board.GetByRole(AriaRole.Button, new() { Name = "Accept game" })).ToBeEnabledAsync();
        await Expect(list.GetByLabel("Your username")).ToHaveValueAsync(blackUsername);
        await Expect(list.GetByText("Invitation received", new() { Exact = true })).ToBeVisibleAsync();

        await browserSteps.SignOutAsync(account, "Sign out", "logout");
        ILocator boardSignIn = board.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Sign in" });
        await Expect(boardSignIn).ToHaveAttributeAsync("href", inviteLogin);
        await Expect(board.Locator(".board")).ToHaveCountAsync(0);
        await Expect(list.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = "Sign in" })).ToBeVisibleAsync();
        await Expect(list.GetByLabel("Your username")).ToHaveCountAsync(0);
        await Expect(list.GetByText("Invitation received", new() { Exact = true })).ToHaveCountAsync(0);

        await board.BringToFrontAsync();
        await boardSignIn.ClickAsync();
        await Expect(board).ToHaveURLAsync(new Uri(fixture.WebOrigin, inviteLogin).AbsoluteUri);
        await browserSteps.SubmitSignInAsync(board, whiteEmail);
        await Expect(board).ToHaveURLAsync(invite);
        await Expect(board.GetByText("You play White.", new() { Exact = true })).ToBeVisibleAsync();
    }

    private static async Task ExpectPlayersAsync(IPage page, string white, string black)
    {
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Chess game", Exact = true })).ToBeVisibleAsync();
        ILocator players = page.Locator(".game-players");
        await Expect(players.Locator("dt")).ToHaveTextAsync(["White", "Black"]);
        await Expect(players.Locator("dd strong")).ToHaveTextAsync([white, black]);
    }

    private static async Task<string> ReadUsernameAsync(IPage page)
    {
        ILocator username = page.GetByLabel("Your username", new() { Exact = true });
        await Expect(username).ToHaveValueAsync(new Regex(@"^player-[0-9a-f]{32}$"));
        return await username.InputValueAsync();
    }

    private static async Task SendInvitationAsync(IPage page, string username)
    {
        await page.GetByLabel("Opponent’s username").FillAsync(username);
        await page.GetByRole(AriaRole.Button, new() { Name = "Send invitation", Exact = true }).ClickAsync();
    }
}
