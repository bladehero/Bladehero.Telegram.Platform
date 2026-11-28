# Bladehero.Telegram.Platform

[![NuGet](https://img.shields.io/nuget/v/Bladehero.Telegram.Platform.svg)](https://www.nuget.org/packages/Bladehero.Telegram.Platform/)
[![Downloads](https://img.shields.io/nuget/dt/Bladehero.Telegram.Platform.svg)](https://www.nuget.org/packages/Bladehero.Telegram.Platform/)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Command-style Telegram bots on .NET 10. Every piece of behaviour is a **command**: a DI-registered class that says
whether it handles an update, then handles it. Commands are found by assembly scanning and run the same under long
polling or a webhook.

```csharp
public sealed class EchoCommand : MessageCommand
{
    protected override Task<bool> CanHandleAsync(TypedCommandRequest<Message> request, CancellationToken token) =>
        Task.FromResult(request.Payload.Text is not null);

    protected override Task HandleAsync(TypedCommandRequest<Message> request, CancellationToken token) =>
        request.Client.SendMessage(request.Payload.Chat, $"Reply: {request.Payload.Text}", cancellationToken: token);
}
```

No registration, no routing table: drop the class in a scanned assembly.

## Contents

- [Packages](#packages)
- [Quick start](#quick-start): [long polling](#long-polling) · [webhook](#webhook) · [configuration](#configuration)
- [Commands](#commands): [typed](#typed-commands) · [raw](#raw-commands) · [slash commands](#slash-commands) ·
  [command menu](#command-menu) · [known users](#known-users) · [buttons with typed data](#buttons-with-typed-data)
- [Execution](#execution): [priorities](#priorities) · [parallelism](#parallelism) · [scopes](#scopes) ·
  [background work](#one-update-at-a-time-and-background-work)
- [Conversations](#conversations): [bound buttons](#buttons-bound-to-a-conversation) ·
  [in a database](#keep-conversations-in-a-database)
- [Sending on your own](#sending-on-your-own): [change messages later](#change-messages-later)
- [Errors and the HttpClient](#errors-and-the-httpclient)
- [History](#history): [entries](#whats-in-an-entry) · [ids](#where-ids-come-from) · [read](#read-it-back) ·
  [privacy](#privacy) · [stores](#stores) · [writing](#writing)
- [Component tests](#component-tests): [start](#start-the-bot) · [configure](#configure-the-app-under-test) ·
  [logs](#logs) · [history](#read-the-history) · [chat](#chat-with-it) · [taps](#tap-buttons) ·
  [files](#send-and-read-files) · [groups](#groups-and-privacy) · [waits](#wait-for-later-messages) ·
  [races](#stage-a-race) · [fake Telegram](#check-and-fail-telegram) · [production apps](#test-a-production-app)
- [Behind a hub](#behind-a-hub): [passes between apps](#calling-another-app-with-a-pass), [passes for a person](#passes-for-a-person),
  [one sign-in](#one-sign-in-through-a-delegate)
- [Samples](#samples)
- [Upgrading](#upgrading)

## Packages

| Package | Contents |
| --- | --- |
| [`Bladehero.Telegram.Platform`](https://www.nuget.org/packages/Bladehero.Telegram.Platform/) | Bot configuration, `ITelegramMessages`, DI wiring. |
| [`Bladehero.Telegram.Platform.Receiving`](https://www.nuget.org/packages/Bladehero.Telegram.Platform.Receiving/) | Commands, scanning, execution, conversations, command menu, error handling, the Telegram lock. |
| [`Bladehero.Telegram.Platform.Receiving.Background`](https://www.nuget.org/packages/Bladehero.Telegram.Platform.Receiving.Background/) | Long-polling and webhook hosting; startup sync of webhook and menu. |
| [`Bladehero.Telegram.Platform.History.InMemory`](https://www.nuget.org/packages/Bladehero.Telegram.Platform.History.InMemory/) | [History](#history) kept in memory, per chat. |
| [`Bladehero.Telegram.Platform.History.EntityFrameworkCore`](https://www.nuget.org/packages/Bladehero.Telegram.Platform.History.EntityFrameworkCore/) | [History](#history) in your database through EF Core. |
| [`Bladehero.Telegram.Platform.Conversations.EntityFrameworkCore`](https://www.nuget.org/packages/Bladehero.Telegram.Platform.Conversations.EntityFrameworkCore/) | [Conversations](#conversations) in your database through EF Core. |
| [`Bladehero.Telegram.Platform.Testing`](https://www.nuget.org/packages/Bladehero.Telegram.Platform.Testing/) | [Component tests](#component-tests) against an in-memory Telegram. |

```sh
dotnet add package Bladehero.Telegram.Platform.Receiving.Background               # pulls in the other runtime packages
dotnet add package Bladehero.Telegram.Platform.History.InMemory                   # history kept in memory
dotnet add package Bladehero.Telegram.Platform.History.EntityFrameworkCore        # history in your database
dotnet add package Bladehero.Telegram.Platform.Conversations.EntityFrameworkCore  # conversations in your database
dotnet add package Bladehero.Telegram.Platform.Testing                            # test projects
```

## Quick start

### Long polling

The bot pulls updates; no public URL needed.

```csharp
using Bladehero.Telegram.Platform.Receiving.Background.LongPolling;
using Microsoft.Extensions.Hosting;

var host = Host.CreateDefaultBuilder(args)
    .ConfigureServices((context, services) =>
        services.AddTelegramLongPollingReceiving(context.Configuration, assemblies: typeof(Program).Assembly))
    .Build();

await host.RunAsync();
```

```json
{ "TelegramReceiverConfiguration": { "Token": "123456:ABC-DEF..." } }
```

A bot can't poll while it has a webhook, so startup deletes one if found — including one a deployed copy of the bot
relies on.

### Webhook

Telegram pushes updates to your endpoint.

```csharp
using Bladehero.Telegram.Platform.Receiving.Background.Webhook;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddTelegramWebhookReceiving(builder.Configuration, assemblies: typeof(Program).Assembly);

var app = builder.Build();
app.UseTelegramWebhook();   // maps POST {UpdateEndpoint}
app.Run();
```

```json
{
  "TelegramWebhookConfiguration": {
    "Token": "123456:ABC-DEF...",
    "BaseUrl": "https://bot.example.com",
    "UpdateEndpoint": "telegram/updates",
    "SecretToken": "a-long-random-string"
  }
}
```

Startup calls `setWebhook` only when the URL or settings changed, or on every start with a secret token, which
Telegram never shows back. Keep the tokens in user secrets or environment variables.

### Configuration

Bind a section — named after the type unless you pass `sectionName` — or configure in code, optionally with up to five
resolved dependencies:

```csharp
services.AddTelegramLongPollingReceiving(configuration, sectionName: "MyBot", assemblies: typeof(Program).Assembly);

services.AddTelegramLongPollingReceiving<ISecrets>(
    (receiver, secrets) => receiver.Token = secrets.BotToken,
    typeof(Program).Assembly
);
```

| Property | Mode | |
| --- | --- | --- |
| `Token` | both | Bot token from [@BotFather](https://t.me/BotFather). **Required.** |
| `ApiBaseUrl` | both | Where the Bot API is, when it isn't Telegram's: your own Bot API server, or a service that answers for one, such as `http://hub:8080`. Only a host and port. Empty means Telegram's. Requests and file downloads both go there. A wrong address is reported when the client is first built, which for a receiving bot is on start. A client you register yourself keeps its own address. |
| `AllowedUpdates` | both | `UpdateType`s to receive. Unset asks for Telegram's default set (all but `ChatMember` and reactions) explicitly, so a list an earlier deployment set doesn't linger. |
| `DropPendingUpdates` | both | Discard updates queued while the bot was down. |
| `SyncCommandMenu` | both | Publish the [command menu](#command-menu) on startup. Default `true`. |
| `CommandMenuScope` | both | `Default`, `AllPrivateChats`, `AllGroupChats` or `AllChatAdministrators`. |
| `Offset`, `Limit` | polling | Update id to resume from; max updates per poll. |
| `BaseUrl`, `UpdateEndpoint` | webhook | Public origin and endpoint path. **Required.** |
| `SecretToken` | webhook | Optional, recommended: 1-256 characters of `A-Z a-z 0-9 _ -`. Sent to Telegram with the webhook; other requests to the endpoint get 401. |

## Commands

### Typed commands

Derive from the base for the update you handle; `CanHandleAsync` and `HandleAsync` get the typed payload.
Commands are **scoped**, so inject anything.

```csharp
public sealed class StartCommand(IUserRepository users) : MessageCommand
{
    protected override Task<bool> CanHandleAsync(TypedCommandRequest<Message> request, CancellationToken token) =>
        Task.FromResult(request.Payload.IsCommand("/start"));

    protected override async Task HandleAsync(TypedCommandRequest<Message> request, CancellationToken token)
    {
        var (_, message, client) = request;   // UpdateId, Payload, Client
        await users.EnsureRegisteredAsync(message.From!.Id, token);
        await client.SendMessage(message.Chat, "Welcome aboard 👋", cancellationToken: token);
    }
}
```

| Base | Payload |
| --- | --- |
| `MessageCommand`, `EditedMessageCommand`, `ChannelPostCommand`, `EditedChannelPostCommand` | `Message` |
| `CallbackQueryCommand` | `CallbackQuery` |
| `InlineQueryCommand`, `ChosenInlineResultCommand` | `InlineQuery`, `ChosenInlineResult` |
| `PollCommand`, `PollAnswerCommand` | `Poll`, `PollAnswer` |
| `ShippingQueryCommand`, `PreCheckoutQueryCommand` | `ShippingQuery`, `PreCheckoutQuery` |
| `MyChatMemberCommand`, `ChatMemberCommand` | `ChatMemberUpdated` |
| `ChatJoinRequestCommand` | `ChatJoinRequest` |

### Raw commands

Implement `ITelegramCommand` to see the whole `Update`; `CommandRequest` deconstructs into `Update` and `Client`:

```csharp
public sealed class AuditCommand(ILogger<AuditCommand> logger) : ITelegramCommand
{
    public Task<bool> CanHandleAsync(CommandRequest request, CancellationToken token) => Task.FromResult(true);

    public Task HandleAsync(CommandRequest request, CancellationToken token)
    {
        logger.LogInformation("Update {Id} of type {Type}", request.Update.Id, request.Update.Type);
        return Task.CompletedTask;
    }
}
```

### Slash commands

```csharp
message.IsCommand("/last");      // true for /last, /last@MyBot and /last 10
message.ArgumentsOf("/last");    // "10", or null
```

Inside an update, a command addressed to another bot isn't the command: `/last@OtherBot` is `false`, which matters in a
group with several bots. The bot learns its username with one `getMe` at startup; if that fails, it logs a Warning and
accepts any `@name` until it can. Outside an update, or with an explicit username, you decide:
`message.IsCommand("/last", botUsername: "MyBot")`, and `null` accepts any. The command ends where Telegram ends it, so
`/last.` and `/last-10` are `/last` too. `ITelegramBotIdentity` gives the bot's own user, from that one `getMe`.

### Command menu

Mark a command with `[BotCommand]` to list it in the menu Telegram shows on `/`:

```csharp
[BotCommand("start", "Start over", Order = 1)]
public sealed class StartCommand : MessageCommand { /* … */ }

[BotCommand("help", "What I can do")]
public sealed class HelpCommand(IBotCommandMenu menu) : MessageCommand
{
    protected override Task<bool> CanHandleAsync(TypedCommandRequest<Message> request, CancellationToken token) =>
        Task.FromResult(request.Payload.IsCommand("/help"));

    protected override Task HandleAsync(TypedCommandRequest<Message> request, CancellationToken token) =>
        request.Client.SendMessage(
            request.Payload.Chat,
            string.Join('\n', menu.Commands.Select(c => $"/{c.Command} - {c.Description}")),
            cancellationToken: token
        );
}
```

- **Order:** ordered commands first (lowest first, unique), then the rest alphabetically.
- **Validated at startup:** unique names of 1–32 `a-z0-9_`, descriptions up to 256 characters, at most 100 commands.
- **Synced at startup** only when it differs. Without any `[BotCommand]` the menu is never touched.
- **Settings:** turn `SyncCommandMenu` off where another environment shares the token. `CommandMenuScope` defaults to
  `Default`; Telegram keeps a menu per scope, so switching scopes leaves the old menu in place.

### Known users

`KnownUserMessageCommand<TUser>` runs only for users your `ITelegramUserResolver<TUser>` recognises; strangers are ignored.

```csharp
services.AddScoped<ITelegramUserResolver<User>, UserResolver>();

internal sealed class UserResolver(IUsers users) : ITelegramUserResolver<User>
{
    public Task<User?> ResolveAsync(long chatId, long userId, CancellationToken token) =>
        users.FindByTelegramIdAsync(userId, token);
}

internal sealed class LastExpensesCommand(IExpenseQueries expenses) : KnownUserMessageCommand<User>
{
    protected override bool Matches(Message message) => message.IsCommand("/last");

    protected override async Task HandleAsync(TypedCommandRequest<Message> request, CancellationToken token)
    {
        var recent = await expenses.RecentAsync(User.Id, token);   // User is resolved
        await request.Client.SendMessage(request.Payload.Chat, Render(recent), cancellationToken: token);
    }
}
```

The resolver gets the chat an update came from and the user who sent it, the same id in a private chat: resolve by
`userId` to know a person in every chat, or by `chatId` to know a chat, such as a household's group. A message without
a sender, or one sent on behalf of a chat (a channel's post in a group, or an anonymous admin), whose sender is only a
placeholder, is declined unresolved.

Startup fails when a known-user command's `ITelegramUserResolver<TUser>` isn't registered, naming the commands.

### Buttons with typed data

Declare a button's data as a record struct, build keyboards from it, and handle it with
`CallbackQueryCommand<TData>`, or `KnownUserCallbackQueryCommand<TUser, TData>` to have the tapper resolved too:

```csharp
[ButtonData("redeem")]
internal readonly record struct Redeem(long OwnerId, int Points);

var card = new InlineKeyboardMarkup()
    .AddButton("Redeem 10", new Redeem(member.UserId, 10))   // redeem:7000000001:10
    .AddButton("Redeem 50", new Redeem(member.UserId, 50));

internal sealed class RedeemButton(MemberDirectory members) : KnownUserCallbackQueryCommand<Member, Redeem>
{
    protected override Task<ButtonCheck> CheckAsync(
        TypedCommandRequest<CallbackQuery> request,
        CancellationToken token
    ) =>
        Task.FromResult(
            Parsed.OwnerId == User.UserId ? ButtonCheck.Accept : ButtonCheck.Reject("Not your card.", showAlert: true)
        );

    protected override async Task HandleAsync(TypedCommandRequest<CallbackQuery> request, CancellationToken token)
    {
        var (ownerId, points) = Parsed;
        members.Spend(ownerId, points);
        await request.Client.AnswerCallbackQuery(request.Payload.Id, $"Redeemed {points}", cancellationToken: token);
    }
}
```

The data is the prefix, then `:` and each field of the constructor, in the invariant culture:

| Field | Written as |
| --- | --- |
| integers | `-1001234567890` |
| `bool` | `1` (or `0`) |
| `Guid` | `0199c3…`, 32 lower-case hex digits |
| enum | `large`, its name in lower case |
| `DateOnly` | `2026-09-29` |
| `string` | `a%3Ab` for `a:b`: `%`, `:` and `@` escaped |
| nullable, `null` | an empty segment: `redeem::10` |

Only this canonical form decodes.

- **Building data:** `keyboard.AddButton(text, button)`, `ButtonData.Button(text, button)` for an
  `InlineKeyboardButton`, and `ButtonData.Encode` and `TryDecode` for the data alone.
- **Size:** Telegram takes 64 bytes; building a bigger button throws `ArgumentException`. Test users have
  Telegram-sized ids, so tests hit the limit where production would.
- **Checked when the receiving services are added**, listing every problem: prefixes (1–32 of `a-z0-9_-`, unique);
  field types, and that every settable value is a constructor parameter; one regular command per button type (or one
  per step); and that a command for a type without `[ButtonData]` overrides `Parse`, as hand-written data still can:

```csharp
// In a CallbackQueryCommand<(string Field, int Step)>
protected override (string Field, int Step)? Parse(string data) =>
    data.Split(':') is ["move", var field, var step] && int.TryParse(step, out var by) ? (field, by) : null;
```

**Checks on a tap.** After `Parse` (and, for known users, the resolver), `CheckAsync` returns `Accept`, `Decline`
(another command's tap) or `Reject(answer, showAlert)`, which is answered instead of running `HandleAsync`; override
`RejectedAsync` to edit or delete the card too. Keep it free of side effects: it runs alongside other commands'
checks. `KnownUserMessageCommand<TUser>` has `AcceptsAsync` for the same.

**Several actions on one card:** an enum field and one command that switches on it, as the Sandbox's `ReceiptChoice`.
Take from a take-once store in `HandleAsync`, not in `CheckAsync`.

**Taps no command takes**, on a registered prefix, are answered: "That button is no longer active." when the data no
longer decodes, and silently otherwise, e.g. for a stranger. Register an `IButtonRefusalHandler`, in any order, to
answer differently. Hand-written data is left alone, and a custom `ITelegramCommandExecutor` does none of this.

**Changing a button.** Buttons already in chats keep their data. A new trailing field with a default keeps them
decoding; any other change makes them "no longer active", unless `Parse` accepts the old form for a while:

```csharp
protected override ExpenseButton? Parse(string data) => base.Parse(data) ?? Legacy(data);
```

Hand-written and typed data live side by side: a prefix matches the whole first segment, so `exp` never claims
`export:1`.

## Execution

Every command whose `CanHandleAsync` returns `true` runs — commands are not exclusive, so logging or rate limiting is
just another command.

### Priorities

```csharp
[CommandPriority(0)]       // runs after unmarked commands
[CommandPriority(1, 0)]    // then global 1: group 0 first, ungrouped commands last
```

Commands are batched by priority and batches run in order: unmarked commands, then by global priority, then by group.

### Parallelism

Within a batch, commands run in chunks of `ParallelCount` (default 5; `null` for one unbounded chunk): the commands of
a chunk run in parallel, chunks one after another.

```csharp
services.Configure<ParallelCommandExecutionConfiguration>(options => options.ParallelCount = 10);
```

To replace dispatch entirely, register your own `ITelegramCommandExecutor` **after** the receiving services; it then
owns [conversation](#conversations) routing too.

### Scopes

Each update gets its own DI scope, shared by its commands. With a non-thread-safe scoped dependency such as a
`DbContext`, set `ParallelCount` to `1` or create a scope inside the command.

### One update at a time, and background work

A polling bot handles one update at a time, so its commands can read and then write the app's state without racing
each other. Background work, such as a timer or a queue consumer, breaks that: it can change the same state, through
`IConversationStore`, `ITelegramMessages` or the app's own data, between an update's read and its write. The Telegram
lock runs such work as if it were an update:

```csharp
services.AddTelegramLock();
```

```csharp
public sealed class Reminders(ITelegramLock telegramLock)
{
    public Task RemindAsync(long chatId, CancellationToken token) =>
        telegramLock.RunAsync(async (services, workToken) =>
        {
            var conversations = services.GetRequiredService<IConversationStore>();
            if (await conversations.GetAsync(new ConversationKey(chatId, chatId), workToken) is null)   // not mid-flow
            {
                await services.GetRequiredService<ITelegramMessages>()
                    .SendAsync(chatId, "Time to log today's spending", token: workToken);
            }
        }, token);
}
```

- **Every update holds it** once it's on, polled or posted to the webhook, for the whole of its handling.
- **`RunAsync`** waits for the lock, runs the work in a DI scope of its own, and releases the lock even when the work
  throws. Waiters go in arrival order. The caller's token cancels the wait, and so does the host beginning to stop.
- **Keep the work short:** every update waits behind it. Do the slow part, such as a call to an AI service, first.
- **The work has no update,** so no `IConversation`: use `IConversationStore`. The history links its calls to no
  update. Its logs keep the caller's log scopes, though: in a task an update started, they still carry the update's
  `TelegramUpdateId`, unless the task was started as below.
- **Not from a handler.** A command, a step or another `RunAsync`'s work already holds the lock, so `RunAsync` there
  throws `InvalidOperationException` rather than wait for itself: do the work directly. A task an update starts
  without awaiting it counts as the update until the update ends, so start work meant to outlive it without the
  update's context. The update's scope is gone by then, so the work resolves what it needs in `RunAsync`'s own, as
  `Reminders` above does (register it as a singleton):

```csharp
using (ExecutionContext.SuppressFlow())
{
    _ = Task.Run(() => reminders.RemindAsync(chatId, CancellationToken.None));
}
```

- **Webhook bots** handle one update at a time too once it's on. Leave it off to keep concurrent updates; taps on
  [bound buttons](#buttons-bound-to-a-conversation) of one conversation still run one after another.
- **An error handler** runs after the failed update has released the lock, so it can't rely on it.
- `IsHeld` and `WaitingCount` show the lock's state, e.g. for a health check.

Without `AddTelegramLock()` nothing changes, and `ITelegramLock` isn't registered.

## Conversations

Multi-step flows: a **conversation** remembers the flow, the step and the data; a **step** is a command that runs only
while the sender is at it.

```csharp
public sealed class SignupCommand(IConversation conversation) : MessageCommand
{
    protected override Task<bool> CanHandleAsync(TypedCommandRequest<Message> request, CancellationToken token) =>
        Task.FromResult(request.Payload.IsCommand("/signup"));

    protected override async Task HandleAsync(TypedCommandRequest<Message> request, CancellationToken token)
    {
        await conversation.StartAsync("signup", "name", token);
        await request.Client.SendMessage(request.Payload.Chat, "What's your name?", cancellationToken: token);
    }
}

[ConversationStep("signup", "name")]
public sealed class SignupNameStep(IConversation conversation, IUserRepository users) : MessageCommand
{
    protected override Task<bool> CanHandleAsync(TypedCommandRequest<Message> request, CancellationToken token) =>
        Task.FromResult(request.Payload.Text?.StartsWith('/') is false);   // let /cancel fall through

    protected override async Task HandleAsync(TypedCommandRequest<Message> request, CancellationToken token)
    {
        await users.RegisterAsync(request.Payload.Text!, token);
        await conversation.EndAsync(token);
        await request.Client.SendMessage(request.Payload.Chat, "Welcome aboard 👋", cancellationToken: token);
    }
}
```

- **Steps go first** while a conversation is active; regular commands run only if every step declines.
- `[ConversationStep("signup")]` without a step runs at any step of the flow. A blank flow or step in
  `[ConversationStep]` fails at startup.
- **Data:** `StartAsync(flow, step, data)`, `MoveToAsync(step, data)` (or `MoveToAsync(step)` to keep it),
  `GetDataAsync<T>()`, all as JSON.
- **Per user per chat:** each group member has their own conversation.
- A change routes the **next** update, not the current one.
- **Storage:** in memory by default and lost on restart; untouched by bots without steps. To keep conversations in
  your database, see [below](#keep-conversations-in-a-database), or register an `IConversationStore` of your own. Use
  the store to start one from a background job, under the [Telegram lock](#one-update-at-a-time-and-background-work)
  when the user's updates could change it meanwhile:

```csharp
await store.SaveAsync(new ConversationKey(chatId, userId), new ConversationState("import", "describe"), token);
```

### Buttons bound to a conversation

Bind the buttons a step shows to the conversation's run, and the library checks every tap on them before any step
runs:

```csharp
await conversation.StartAsync("coffee", "size", order, token);
var binding = await conversation.BindAsync(token);
var card = await client.SendMessage(chat, "What size?",
    replyMarkup: new InlineKeyboardMarkup().AddButton("Large", new PickSize(CoffeeSize.Large), binding),
    cancellationToken: token);
await conversation.MoveToAsync("size", order with { CardId = card.Id }, token);
```

- The button carries its user and run (`@7000000001.k3j9x2ab`), about 20 of the 64 bytes.
- A tap by someone else is answered "That button isn't yours."; one from an ended or replaced run, or that no step of
  the run takes, "That button is no longer active." Nothing is edited; an `IButtonRefusalHandler` answers differently.
- A typed button handled by a step must be bound: an unbound one never reaches the step, and a warning says so.
- Bind the buttons of one run of a flow; pagers, lasting notices and buttons for someone else's chat stay unbound.
- An app whose own store can't keep `ConversationState.Id` binds nothing: it checks its card id in `CheckAsync` and
  refuses a stale one with `ButtonCheck.Reject(…)`.
- **Persistence:** a store must keep `ConversationState.Id`, or bound buttons stop working after a reload. The
  in-memory store loses it on restart, so old buttons become "no longer active"; the
  [EF Core store](#keep-conversations-in-a-database) keeps it.
- **Background jobs:** save `new ConversationState(flow, step, data) { Id = ConversationState.NewId() }` and bind with
  `new ConversationBinding(userId, id)`.
- **Concurrency:** within one process, bound taps on one conversation run one after another, e.g. concurrent webhook
  requests; several app instances still race.
- A custom `ITelegramCommandExecutor` makes none of these checks.

### Keep conversations in a database

From `Bladehero.Telegram.Platform.Conversations.EntityFrameworkCore`: map the conversations into your own context, add a
migration, and pick the store:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapTelegramConversations();
```

```sh
dotnet ef migrations add AddTelegramConversations
```

```csharp
services.AddTelegramConversations().UseEntityFrameworkCore<BudgetContext>();
```

- It writes through a context instance of its own, so it never mixes with the app's changes. `AddDbContext`, a factory
  and a pool all work.
- It keeps the run id, so [bound buttons](#buttons-bound-to-a-conversation) keep working after a restart.
- A failed save fails the update, so the error handler sees it, rather than the user silently staying at the old step.
- `MapTelegramConversations(tableName, schema)` picks the table, `TelegramConversations` by default.
- Startup fails when the context isn't registered or doesn't map the conversations.
- Apply the migration before the host starts, e.g. before `app.Run()`: once any step is registered, every update from a
  user in a chat reads the store, so a missing table fails the first one.
- Any relational provider works; it needs EF Core 10.0.10 or later.
- On SQLite, change the conversation after committing your own write transaction, not inside it: the store writes
  through a connection of its own, which waits for your commit and fails once the command times out.

## Sending on your own

Replies use the request's client. Messages the bot starts itself — reminders, alerts — and messages it changes later
go through `ITelegramMessages`. The receiving setups register it; an app that only sends needs just the core package:

```csharp
services.AddTelegramBot(configuration);   // binds TelegramBotConfiguration: { "Token": "…" }
```

```csharp
public sealed class LimitAlerts(ITelegramMessages messages)
{
    public Task WarnAsync(long chatId, string text, CancellationToken token) =>
        messages.SendAsync(chatId, text, token: token);
}
```

For more than text (files, other options), inject the bot's `ITelegramBotClient`: the same client the library
receives and replies with. To build it differently, e.g. for a local Bot API server, register your own
`ITelegramBotClient` as a singleton, before or after these calls, and the library uses that one too:

- Each of the library's services resolves it once and keeps it (the webhook endpoint per request). A scoped
  registration fails when scopes are validated, and a typed `IHttpClientFactory` client is captured once per service
  (set `PooledConnectionLifetime` on its handler if DNS changes matter).
- `httpClientFactory` applies only to the client the library builds; configure your own client's `HttpClient` yourself.
- Register it as `ITelegramBotClient`: one registered only as `TelegramBotClient` leaves the library building a second.
- A client for another bot goes under a key (`AddKeyedSingleton<ITelegramBotClient>("alerts", …)`), or it becomes this
  bot's client.

### Change messages later

`ITelegramMessages` changes the bot's messages later by `TelegramMessageRef`, a plain value to store.

```csharp
var card = await messages.SendAsync(chatId, "Nick, you have 50 points.", keyboard, token: token); // store it
card = await messages.ShowAsync(card, "Nick, you have 40 points.", keyboard, token: token);       // edit, or send fresh
card = await messages.ReplaceAsync(card, "Nick, you have 40 points.", keyboard, token: token);    // fresh at the bottom
await messages.ShowKeyboardAsync(card, submenu, token); // swap the buttons, keep the text
await messages.ClearKeyboardAsync(card, token);         // keep the text, no more taps
await messages.DeleteAsync(card, token);                // gone, or at least no keyboard
```

Telegram's rules are built in:

- "Not modified" is success.
- A message that can't be edited any more is shown in a fresh one. A fresh message is always sent before the old one
  is removed, so a failed send keeps the card.
- "Already deleted" is success. After 48 hours Telegram won't delete a message, except in a supergroup or channel
  where the bot may delete messages, so its keyboard comes off instead.
- Inline-mode messages can be shown and cleared, not replaced or deleted.
- `ShowAsync` and `ReplaceAsync` remove a message they can't show on: give them the bot's own messages. `DeleteAsync`
  takes any message the bot may delete.
- Two `ReplaceAsync` calls on one card at once send two fresh cards.

`SendAsync` takes any reply markup; `ShowAsync`, `ReplaceAsync` and `ShowKeyboardAsync` take an inline keyboard, as
edits do.

To store a handle, keep its `ChatId` and `MessageId` (or `InlineMessageId`) in columns of your own and rebuild it;
System.Text.Json round-trips it, e.g. in conversation data. For a message sent or tapped another way,
`TelegramMessageRef.From(message)` or `From(callbackQuery)` gives its handle.

Forum topics: edits work in place, but fresh messages go to General. Business messages aren't supported: use
`ITelegramBotClient` with `businessConnectionId`.

Unit tests get the service from a container (`AddTelegramBot` with your fake client registered first), or mock
`ITelegramMessages`.

Without a stored handle, [history](#history) can find the card by its buttons:

```csharp
var card = await history.FindLatestWithButtonAsync<Redeem>(chat.Id, x => x.OwnerId == userId, token);
card = card is { } old ? await messages.ReplaceAsync(old, text, keyboard, token: token)
                       : await messages.SendAsync(chat.Id, text, keyboard, token: token);
```

- It reads the chat's latest 500 entries for the newest message still showing a matching button.
- It finds typed buttons only; hand-written data counts when a `[ButtonData]` record of the same shape decodes it.
- It needs `KeepJson`, on by default.
- It's best effort: a missed card just means a fresh one is sent.

## Errors and the HttpClient

Receiver errors go to `ITelegramErrorHandler`. The default one logs every error: one from an update at Error, a
timed-out call included, and a failed poll at Warning; shutdown's own cancellation isn't an error and never reaches it.
Each `TelegramError` carries the `Exception` and the `Update` being handled (`null` for a failed poll), so a handler can
tell the user something went wrong. Replace it by registering your own **after** the receiving services:

```csharp
services.AddScoped<ITelegramErrorHandler, SentryTelegramErrorHandler>();
```

Long polling keeps running after any failure: a command that throws, even a stray `OperationCanceledException` such as
an `HttpClient` timeout, a command graph that can't be built, or an error handler that throws itself (that is logged).
After a failed poll, e.g. while Telegram is unreachable, it waits 1 s before polling again, doubling up to 30 s while
polls keep failing. The wait uses the app's `TimeProvider` when one is registered, and the system clock otherwise.

The webhook endpoint answers 200 once handling has started, even if a command or the error handler fails, so Telegram
doesn't deliver the update again. It answers otherwise only with 401 without the secret token, 400 for a body that
isn't an update, or 500 when the update handler can't be built. With the
[Telegram lock](#one-update-at-a-time-and-background-work) on, an update whose request ends while it waits for the
lock, e.g. on a request timeout, gets 503: nothing of it ran, so Telegram sends it again.

`AddTelegramBot` and the `IConfiguration` overloads of the receiving methods take an `httpClientFactory` for proxies,
IPv4, retries or logging. It builds the library's client, so it doesn't apply to a client you register yourself:

```csharp
services.AddTelegramLongPollingReceiving(
    configuration,
    httpClientFactory: _ => new HttpClient(new SocketsHttpHandler { ConnectCallback = Ipv4OnlyConnectCallback }),
    assemblies: typeof(Program).Assembly
);
```

## History

The history is an append-only record of the bot's Telegram traffic: every update it gets and every Bot API call it
makes. Telegram doesn't let a bot read a chat's past, so it has to be captured as it passes.

```csharp
services.AddTelegramHistory().UseInMemory();   // a store, see Stores
```

Register an `ITelegramBotClient` of your own **before** `AddTelegramHistory`; startup fails otherwise. The library's
own registrations may come before or after. Only that client's calls are recorded: not a keyed client for another bot,
nor a `TelegramBotClient` injected by its type or built by hand.

- A test that replaces the client calls `AddTelegramHistory()` again after it.
- An app that decorates the client itself does so before `AddTelegramHistory`.
- An app's own receiving loop passes the container's `ITelegramBotClient` to the update handler, or its commands' calls
  aren't recorded.

### What's in an entry

Each event is one `TelegramHistoryEntry`. Entries never change: an edit or a deletion is an entry of its own. An update
or call about several messages is an entry per message: `sendMediaGroup`, `copyMessages`, `forwardMessages`,
`deleteMessages` and `deleted_business_messages`.

| Field | Holds |
| --- | --- |
| `Id` | The store's id, increasing in the order entries were recorded. |
| `Time` | When the bot got the update, or when the call finished. |
| `Direction` | `Incoming` for an update, `Outgoing` for a call. |
| `Kind` | The update's type, such as `callback_query`, or the call's method, such as `sendMessage`. |
| `UpdateId` | The update's id; for a call, the update the bot was handling when it made it. |
| `ChatId` | The chat it happened in. |
| `UserId` | The user who sent the update, or the user a call is about. |
| `MessageId` | The message it's about, within the chat. |
| `InlineMessageId` | The inline-mode message it's about; such a message has no chat. |
| `Text` | The text or caption, as Telegram shows it when the call returns the message, otherwise as sent; a button's data, or an inline query. |
| `FileId`, `FileName` | The file's id and name; never its bytes. |
| `ErrorCode`, `Error` | Why a call failed: Telegram's code and description, or the exception's message. |
| `Json` | The update, or the call's request and result, as Bot API JSON as Telegram.Bot serializes it, so unknown fields and defaults are left out. |

`ToString()` sums an entry up in one line, e.g. `sendMessage: Hi (403 Forbidden: bot was blocked by the user)`.

Polling's `getUpdates` and file downloads aren't recorded; the `getFile` before a download is.

A call carries the update it was made for:

- A call made while handling an update has that update's `UpdateId`.
- Work the update started but didn't await, such as a `Task.Run`, inherits it.
- Work run through [`ITelegramLock.RunAsync`](#one-update-at-a-time-and-background-work) carries none, even when an
  update started it.
- An error handler's calls are linked to the failed update.
- Calls from hosted services carry none. Start long-lived loops outside updates, or with
  `ExecutionContext.SuppressFlow()`, or each of their calls names the update that started them.

### Where ids come from

A call's ids come from its result when it has one, such as the message sent, and otherwise from the request.

| Update or call | Ids |
| --- | --- |
| A callback query | The tapped message's chat and id; a tap on an inline-mode message has only `InlineMessageId`. |
| A channel post | No `UserId`. |
| A poll answer | `UserId`, or `ChatId` when a channel voted. |
| `chat_member`, `my_chat_member` | `UserId` is whoever made the change. |
| A guest message | No `ChatId`; a reply sent with `answerGuestQuery` has its `InlineMessageId`, but its text only in `Json`. |
| A chat given as `@username` | `ChatId` only when the call returns the message; otherwise the name stays in `Json`, and no message ids are kept. |
| `copyMessage` | `MessageId` is the copy's. |
| `copyMessages` or `forwardMessages` that failed | No `MessageId`: the ids it was given are the source chat's. |
| An inline message's edit | `InlineMessageId`, and no chat; `Kind` is still the method, such as `editMessageText`. |
| `getFile` | `FileId`. |

A call with no chat, user or inline message of its own, such as answering a tap, takes the chat and user of the update
it was made for.

A call Telegram refused has its `ErrorCode` and description in `Error`. One that failed otherwise, such as a timeout,
has only the exception's message.

### Read it back

Inject `ITelegramHistory`. `ReadAsync` returns the latest `Limit` entries (100 unless set) that match every filter set,
oldest first. A read waits up to 2 seconds for what was recorded before it to be stored, so a handler sees the update
it's handling and its own calls; while the store is failing, it reads what's stored without waiting.

| Query | Entries |
| --- | --- |
| `ChatId` | The chat's. |
| `MessageId` | The message's: its sending, edits, taps and deletion. Needs `ChatId`. |
| `InlineMessageId` | The inline-mode message's. |
| `UpdateId` | The update's, and the calls made while handling it. |
| `Since` | From this time on. |
| `BeforeId` | Older than this `Id`. |

Update ids are unique only over recent traffic: after a week without updates, Telegram picks the next one at random.

A chat's recent past as context for an LLM:

```csharp
var recent = await history.ReadAsync(new() { ChatId = chat.Id, Limit = 50 }, token);
var transcript = string.Join('\n', recent
    .Where(x => x.Text is not null && x.Error is null
        && x.Kind is "message" or "edited_message" or "sendMessage" or "editMessageText")
    .Select(x => x.Direction == TelegramHistoryDirection.Incoming ? $"User: {x.Text}" : $"Bot: {x.Text}"));
```

A tap carries its button's data, not its label; the label is in the tapped message, in `Json`.

To page further back, read `query with { BeforeId = page[0].Id }` until a page comes back empty.

### Privacy

- `KeepJson = false` keeps every field but `Json`.
- `Filter` changes or drops each entry before it's stored: return it, changed with `with` if need be, or `null` to
  drop it. Redacting `Text` alone leaves it in `Json`.
- Secrets in requests, `secret_token` and `provider_token`, the bot tokens `getManagedBotToken` and
  `replaceManagedBotToken` return, and the pass `getHubPass` returns, are always left out of `Json`.
- URLs, such as `setWebhook`'s, can carry secrets of your own; drop or redact them with `Filter`.

```csharp
services.AddTelegramHistory(history =>
{
    history.KeepJson = false;
    // sendMessageDraft is recorded once per streamed draft.
    history.Filter = entry => entry.Kind is "sendChatAction" or "sendMessageDraft" ? null : entry;
});
```

A filter that needs services is set through the options API:

```csharp
services.AddOptions<TelegramHistoryOptions>()
    .Configure<IPrivacy>((history, privacy) => history.Filter = privacy.Redact);
```

### Stores

A store keeps the entries; pick one after `AddTelegramHistory()`, or bring your own. Startup fails without one.

#### In memory

From `Bladehero.Telegram.Platform.History.InMemory`:

```csharp
services.AddTelegramHistory().UseInMemory(maxEntriesPerChat: 1000);
```

- It keeps the latest `maxEntriesPerChat` entries of each chat; entries without a chat, such as inline queries, share
  one such cap.
- It's lost on restart.
- Memory grows with the number of chats, so it suits development, tests and small bots.

#### EF Core

From `Bladehero.Telegram.Platform.History.EntityFrameworkCore`: map the history into your own context, add a migration,
and pick the store:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapTelegramHistory();
```

```sh
dotnet ef migrations add AddTelegramHistory
```

```csharp
services.AddTelegramHistory().UseEntityFrameworkCore<BudgetContext>(maxAge: TimeSpan.FromDays(180));
```

- It writes through a context instance of its own, so it never mixes with the app's changes. `AddDbContext`, a factory
  and a pool all work.
- Any relational provider works; it needs EF Core 10.0.10 or later.
- `maxAge` deletes older entries hourly; without it, everything is kept.
- `MapTelegramHistory(tableName, schema)` picks the table, `TelegramHistory` by default.
- Startup fails when the context doesn't map the history. A missing migration shows as an error log on the first write.
- Apply the migration before the host has finished starting, e.g. before `app.Run()` or in a hosted service's start:
  startup's own calls are stored then.
- In tests, don't share one in-memory SQLite connection with this store: the history writes in the background at the
  same time, and a `SqliteConnection` isn't thread-safe. Use a file database, or `UseInMemory()`.
- On SQLite, a history read inside your own open write transaction waits up to 2 s, and the history's write waits for
  your commit.

#### Your own store

Implement `ITelegramHistoryStore` and register it:

```csharp
services.AddTelegramHistory().Services.AddSingleton<ITelegramHistoryStore, MyStore>();
```

- `AppendAsync` gets each batch oldest first and gives each entry an increasing `Id`. One writer calls it, one batch at
  a time.
- `ReadAsync` answers a query as in [Read it back](#read-it-back); `Since` is inclusive, `BeforeId` exclusive. A
  write-only store may throw `NotSupportedException`.
- A scoped store, e.g. one over a `DbContext`, gets a scope of its own for each batch and each read.

### Writing

Recording never makes the bot wait for the store, and never throws into it. Entries are stored by a hosted service, so
history needs a running host (`IHost` or `WebApplication`); without one nothing is stored.

- Entries wait in a bounded queue (`QueueCapacity`, 10 000) and are stored in the background, in batches.
- When the queue is full, new entries are dropped, with a warning at most once a minute that counts them.
- A store that fails is logged as an error; that batch is dropped and later ones are stored.
- Storing starts once every hosted service has started; what's recorded before waits in the queue.
- On shutdown, what's queued is stored within the host's shutdown timeout; a warning counts anything left.
- `ITelegramHistory.FlushAsync` waits until everything recorded so far is stored.

## Component tests

`Bladehero.Telegram.Platform.Testing` runs your bot end to end against an in-memory Telegram: real hosting, no token,
no network, no sleeps.

### Start the bot

A bot on a generic host that long-polls: register it as its composition root does, with any type from its assembly.

```csharp
await using var bot = await TelegramTestHost.ForLongPollingAsync(services =>
    services.AddTelegramLongPollingReceiving(receiver => receiver.Token = "unused", typeof(StartCommand).Assembly));
```

Or take the whole builder, to set configuration, the environment or logging too:

```csharp
await using var bot = await TelegramTestHost.ForLongPollingAsync(builder =>
{
    builder.Configuration.AddInMemoryCollection([new("TelegramReceiverConfiguration:Token", "unused")]);
    builder.Services.AddTelegramLongPollingReceiving(builder.Configuration, assemblies: typeof(StartCommand).Assembly);
});
```

An ASP.NET Core app that long-polls: start its public `Program` via WebApplicationFactory.

```csharp
await using var bot = await TelegramTestHost.ForLongPollingAsync<Program>(web =>
    web.UseSetting("Telegram:Token", "unused"));
```

An ASP.NET Core app with a webhook: the same, and each update is posted to the webhook the app set.

```csharp
await using var bot = await TelegramTestHost.ForWebhookAsync<Program>(web =>
{
    web.UseSetting("Telegram:BaseUrl", "https://bot.example.com");
    web.UseSetting("Telegram:UpdateEndpoint", "telegram/updates");
});
```

All return once startup (webhook, command menu) is done; an app started with the wrong one fails the test and names
the right one. For the web apps the test project references the app; if the factory can't find the app's content root,
also reference `Microsoft.AspNetCore.Mvc.Testing`.

An app with its own `WebApplicationFactory<Program>` passes a function that creates it. Its configuration still
applies, and the host disposes it. It's a function, not an instance: an instance started elsewhere would run with the
real Telegram client.

```csharp
await using var bot = await TelegramTestHost.ForLongPollingAsync(() => new BudgetApiFactory());
```

`bot.CreateClient()` reaches the app's other endpoints, in either mode:

```csharp
using var client = bot.CreateClient();
var health = await client.GetStringAsync("/health");
```

`services.BeforeStart(...)` runs once the app is built, before any hosted service starts, so before the first poll or
`setWebhook`. In an ASP.NET Core app, the app's own code before `Run()`, such as its migrations, has already run, which
makes it the place to seed:

```csharp
await using var bot = await TelegramTestHost.ForLongPollingAsync<Program>(web =>
    web.ConfigureTestServices(services =>
        services.BeforeStart(async (provider, token) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var budgets = scope.ServiceProvider.GetRequiredService<BudgetContext>();
            budgets.Limits.Add(new Limit("Groceries", 300));
            await budgets.SaveChangesAsync(token);
        })));
```

Actions run in the order added, and one that throws fails the start.

The bot's `ITelegramBotClient` talks to the fake, and so does an `ITelegramBotClient` or `TelegramBotClient` the app
registers itself. A client registered in DI is swapped, by instance or by factory. One built by hand isn't:
one in `Program`, or one inside another service's constructor or factory (e.g.
`new MyNotifier(new TelegramBotClient(token))`) still talks to Telegram, so give the tests a dummy token.

### Configure the app under test

**Settings.** `web.UseSetting(key, value)` reaches the app as a command-line argument, so it beats everything
`WebApplication.CreateBuilder` loads by default (appsettings, user secrets in Development, environment variables),
values read before `Build()` included. `ConfigureAppConfiguration` only reaches what the app reads after `Build()`.

**Sources the app adds itself.** One added after `CreateBuilder`, such as an explicit `AddUserSecrets`, `AddJsonFile`,
`AddEnvironmentVariables` or a vault, comes after the command line and beats `UseSetting`. Don't re-add sources
`CreateBuilder` already provides, or add `builder.Configuration.AddCommandLine(args)` after your own.

**User secrets.** The app still runs in Development, so the developer's user secrets load underneath, and a key the
test doesn't set comes from them. Set every setting that changes behaviour, even to `""`. The Telegram client is
swapped regardless; replace every other external service, or override its key. `web.UseEnvironment("Testing")` skips
user secrets and `appsettings.Development.json`, at a price: outside Development, the app's container is no longer
validated on build.

**External services**, such as an AI client, get a stand-in. On a generic host, register it after the bot's own
registrations, as the last one wins:

```csharp
await using var bot = await TelegramTestHost.ForLongPollingAsync(services =>
{
    services.AddBudgetBot(configuration);                                     // the app's registrations
    services.AddSingleton<IReceiptReader>(new ScriptedReader("Milk 2.50"));   // the stand-in, last
});
```

In an ASP.NET Core app, replace it once the app has registered its own:

```csharp
await using var bot = await TelegramTestHost.ForLongPollingAsync<Program>(web =>
    web.ConfigureTestServices(services =>
        services.Replace(ServiceDescriptor.Singleton<IReceiptReader>(new ScriptedReader("Milk 2.50")))));
```

**Seed users** the app must know before it starts with the ids Telegram will give them. The ids are Telegram-sized,
from 7 000 000 001, so use `UserIdOf`, never hard-coded ids:

```csharp
var api = new FakeBotApi();
var nick = api.UserIdOf("Nick");   // the id PrivateChat("Nick") gets later

await using var bot = await TelegramTestHost.ForLongPollingAsync<Program>(
    web => web.UseSetting("Budget:Owners:0", nick.ToString()),
    api);

var chat = bot.PrivateChat("Nick");   // open it before the bot writes to Nick
```

**An app behind a hub** (see [Behind a hub](#behind-a-hub)) says who `getHubPeople` answers with. A fake's `HubApp` is the
manifest the app last sent, and `TopicsEnabled` is the bot's Threaded Mode, for `createForumTopic` and the threads of
what's sent:

```csharp
var api = new FakeBotApi();
api.SetHubPeople((nick, "Ник"), (kate, "Катя"));
```

**A service in front of Telegram**, which calls the Bot API itself instead of through a bot client, gets the fake as an
HTTP handler. Its calls count in `Calls` and can fail like a client's, but `Sent<TRequest>` doesn't have them, since it
reads a client's requests. It reads parameters from the body, as JSON or a form, not from the URL. Telegram only knows
`FakeBotApi.Token`, so a key that wasn't swapped for it gets a 401:

```csharp
var api = new FakeBotApi();
var telegram = new HttpClient(api.CreateHandler());

var me = await telegram.PostAsync($"https://api.telegram.org/bot{FakeBotApi.Token}/getMe", content: null);
```

### Logs

`bot.Logs` holds what the bot logged from Debug up, startup included, whatever levels or providers the app sets. Each
entry has the update it was logged for, from the `TelegramUpdateId` log scope the library opens per update, or `null`
outside any update:

```csharp
await nick.SendsAsync("/limit groceries 300");

bot.Logs.Should().Contain(x => x.Level == LogLevel.Warning && x.Message == "Limit raised by Nick");
```

`bot.FailOnErrorLogs = true` fails an action when the bot logs an Error or Critical entry for its update or outside any
update. The message names the entry, and the entry's exception is the inner one. It's off by default, and an error the
action rethrows anyway isn't reported twice. It counts from when it's turned on, so check startup errors in
`bot.Logs`. An error logged by work an update started but didn't wait for fails the next action.

To send logs elsewhere too, such as to the test output, add a provider with `builder.Logging.AddProvider(...)` in the
builder overload, or with `web.ConfigureLogging(logging => logging.AddProvider(...))` in an ASP.NET Core app.

### Read the history

With [history](#history) on, each action also waits until the bot's history is written, so `bot.History` reads
everything the bot did, including messages sent later once they've arrived:

```csharp
await nick.SendsAsync("/coffee");
await nick.TapsAsync("Large");

var tap = (await bot.History.ReadAsync(new() { ChatId = nick.Chat.Id }))
    .Last(x => x.Kind == "callback_query");
(await bot.History.ReadAsync(new() { UpdateId = tap.UpdateId }))
    .Select(x => x.Kind).Should().Equal("callback_query", "answerCallbackQuery", "editMessageText", "sendMessage");
```

A store that fails logs an error, which `FailOnErrorLogs` reports. An app that registers its own client after
`AddTelegramHistory` fails to start in tests, as in production.

### Chat with it

```csharp
var nick = bot.PrivateChat("Nick");
var anna = bot.GroupChat("Family").Member("Anna");

await nick.SendsAsync("/coffee");

nick.LastMessage.Text.Should().Be("What size?");
nick.LastMessage.Buttons.Should().Equal("Small", "Medium", "Large", "Cancel");
nick.Messages.Select(x => x.ToString())
    .Should().Equal("Nick: /coffee", "Bot: What size? [Small] [Medium] [Large] [Cancel]");
```

Each action returns once the bot is done. Chats show both sides, with edits applied and deletions gone. A name is one
user everywhere.

| `TestUser` | |
| --- | --- |
| `SendsAsync`, `SendsPhotoAsync`, `SendsVoiceAsync`, `SendsDocumentAsync` | Send; return the message as posted. |
| `SendsAlbumAsync`, `SendsDocumentAlbumAsync` | Send 2 to 10 photos or files as one album. |
| `EditsAsync(message, text)` | Edit the user's own text message. |
| `TapsAsync(text or predicate, on?)`, `TapsAsync<TButton>(which?, on?)` | Tap an inline button; return the bot's answer. |
| `TapsAsync(…, on, asShown)` | Tap a button as a stale view showed it. |
| `RepliesAsync(message, text)` | Reply to a message. |
| `ReactsAsync(message, emoji)` | React with one of Telegram's reaction emoji, or take it back with `null`. |
| `PressesAsync(label)` | Press a reply keyboard button; `ReplyKeyboard` shows the keyboard. |
| `BlocksBotAsync()`, `UnblocksBotAsync(restart?)` | Block the bot in a private chat, or unblock it. |
| `WaitForMessageAsync(match, after?, timeout?)` | Wait for a message the bot sends later; also on `TestChat`. |
| `LastReply` | The newest message the bot sent; an edit doesn't move it. |
| `Current(message)` | A message as it now stands, or `null` once deleted. |
| `RevisionsOf(message)` | Every state a message has had, oldest first. |

A sent message is a snapshot that stays valid even if the bot deletes it. A user can edit their own text message: the
chat shows the edit, and the bot gets an `edited_message`.

```csharp
var order = await nick.SendsAsync("2 coffees");
await nick.EditsAsync(order, "3 coffees");
```

`RevisionsOf` shows what a message went through, such as a notice that became the result:

```csharp
await nick.SendsPhotoAsync(receipt);
nick.RevisionsOf(nick.LastReply).Select(x => x.Text)
    .Should().Equal("Reading…", "Milk 2.50, bread 1.20");
```

A reply reads as `Nick (↩ Bot: What size?): Large`. While the bot's `ForceReply` asks a user to reply, their next
`SendsAsync` is sent as that reply, as the app opens the field so.

A user can have a last name, a username and a language, kept once given:
`bot.PrivateChat("Nick", username: "nick_d", languageCode: "uk")`, and the same on `Member`.

A user who blocks the bot sends it a `my_chat_member` update; the bot's sends to that chat then fail with 403, while its
edits, deletions and answers to taps still go through (unverified against Telegram). Reactions reach the bot only when
it asks for `message_reaction`, and in a group only as an admin; in a private chat without admin rights (unverified).

An action waits up to `bot.UpdateTimeout` (30 s, no limit under a debugger), then says whether the bot never fetched
the update or is stuck in a command. A bot that long-polls, on a generic host or in an ASP.NET Core app, fails the
action at once with the cause if its host stops or one of its background services fails; webhook delivery has no such
check, as a stopped app refuses the post anyway.

An error belongs to the action that caused it: each action rethrows the first error its own update raised, even when
users act at once, and the app's own `ITelegramErrorHandler` still runs, so what it does (an apology to the user, say)
can be checked. If that handler throws too, the action throws an `AggregateException` of the error and then the
handler's failure. A failed poll is rethrown by the next action; an update the test stopped waiting for fails nothing.

### Tap buttons

```csharp
await nick.SendsAsync("/coffee");
var first = nick.LastMessage;
await nick.SendsAsync("/coffee");

var answer = await nick.TapsAsync("Medium");            // on the newest message showing it
var stale = await nick.TapsAsync("Large", on: first);   // on a given message, as it now stands

answer.IsAnswered.Should().BeTrue();
stale.ToString().Should().Be("Notification: That button is no longer active.");
```

An answer reads as `Notification: …`, `Alert: …`, `Answered silently` or `No answer`.

Where labels repeat, such as a ◀ and a ▶ for each of two fields, pick the button by its data; tapping a repeated label
by text fails and points there:

```csharp
await nick.TapsAsync(b => b.CallbackData == "date:next");
```

[Typed buttons](#buttons-with-typed-data) are tapped and read by their data:

```csharp
await nick.TapsAsync<Redeem>(x => x.Points == 50);
nick.LastMessage.ButtonsOf<Redeem>().Should().Equal(new Redeem(nick.Id, 10), new Redeem(nick.Id, 50));
```

Tapping a button nobody sees fails the test and lists the buttons that are there.

A tap uses the message as it now stands, so a button the bot has since removed can't be tapped again. A double tap is
two taps at once:

```csharp
var answers = await Task.WhenAll(nick.TapsAsync("Add", on: card), nick.TapsAsync("Add", on: card));
```

To act as a view that hasn't seen an edit yet, tap a snapshot `asShown`:

```csharp
var card = nick.LastMessage;   // a snapshot, buttons and all
// … the bot edits the card …
var answer = await nick.TapsAsync("Large", on: card, asShown: true);
```

The button and its data come from the snapshot. The bot gets the message as it now stands, or only its chat and id with
date 0 once it's deleted, as from Telegram.

### Send and read files

```csharp
await nick.SendsPhotoAsync(bytes, caption: "Lunch");
await nick.SendsVoiceAsync(bytes, TimeSpan.FromSeconds(3));
await nick.SendsDocumentAsync(bytes, "report.csv");

var report = nick.LastMessage.Document!;   // also .Photo and .Voice
report.FileName.Should().Be("report.csv");
report.ReadAsString().Should().Be("a,b");
```

A photo comes in four sizes, smallest first, as from Telegram; only the largest downloads as the photo's bytes.

An album is 2 to 10 photos or files in one media group, each its own message and update, sent once the bot has handled
the one before; its caption goes under the first photo, or under the last file as the apps put it:

```csharp
await nick.SendsAlbumAsync([front, back], caption: "Receipt");
await nick.SendsDocumentAlbumAsync([new(march, "march.csv"), new(scan, "scan", "application/pdf")], caption: "Q2");
```

Each `TestDocument` has its bytes, its name and, when the extension doesn't tell, its MIME type. A webhook bot gets an
album's items one by one in tests too, where real Telegram may post them at once.

For a hand-built update, store the user's file first; the bot downloads it as a sent one:

```csharp
var photo = bot.Api.StoreUserPhoto(bytes);                    // sizes, smallest first
var report = bot.Api.StoreUserDocument(bytes, "report.csv");  // also StoreUserVoice(bytes, duration?)
await bot.SendAsync(new Update { Message = new Message { /* … */ Photo = photo } });
```

### Groups and privacy

In a group, the fake applies BotFather's group privacy, on by default as for a new bot: a bot that isn't an admin gets
only commands for it (`/coffee`, `/coffee@test_bot`), replies to its own messages and mentions of `@test_bot`. Taps
always reach it. A message it wouldn't get is still posted to the chat, and the action returns at once without waiting
for the bot. An edit reaches the bot only if the message did.

A bot that must read plain text in a group is made an admin, has privacy turned off in @BotFather, or asks for the text
with a `ForceReply`, whose answer is a reply to it:

```csharp
var office = bot.GroupChat("Office");
await office.MakesBotAdminAsync();   // or bot.Api.PrivacyMode = false
await office.Member("Anna").SendsAsync("Anna");
```

`DemotesBotAsync` takes the rights back, and both send the bot a `my_chat_member` update when it asks for one. In a
group, the bot may delete others' messages only as an admin allowed to; in a private chat it may delete the user's.

### Wait for later messages

A message the bot sends after the update was handled, such as a notification from a background job, is waited for:

```csharp
var import = await nick.SendsAsync("/import");   // answers "Importing…" and imports in the background
var done = await nick.WaitForMessageAsync(x => x.Text?.StartsWith("Imported") is true, after: import);
```

It returns the newest matching message, or else the first to match later, new or edited. Without `after:`, a match
already in the chat, such as an earlier import's notice, is returned at once; with it, only messages newer than the
given one count. It looks again on every change to the chat, without polling, and after `UpdateTimeout` fails showing
the chat.

A message that waits on a timer comes as soon as the test moves the clock on, when the bot takes its time from an
injected `TimeProvider` (`Task.Delay(delay, timeProvider, token)`). Register a `FakeTimeProvider`, from
`Microsoft.Extensions.TimeProvider.Testing`, after the bot's own registrations:

```csharp
var time = new FakeTimeProvider();
await using var bot = await TelegramTestHost.ForLongPollingAsync(services =>
{
    services.AddReminderBot(configuration);          // the app's registrations
    services.AddSingleton<TimeProvider>(time);       // the clock, last
});
var nick = bot.PrivateChat("Nick");
await nick.SendsAsync("/remind 1m");

time.Advance(TimeSpan.FromMinutes(1));
var reminder = await nick.WaitForMessageAsync(x => x.Text?.StartsWith("⏰") is true);
```

A timer must exist before the test moves the clock: start it while the update is handled (as the `Sandbox` barista's
`OrderQueue` does) or at startup (e.g. a periodic scan's `new PeriodicTimer(period, timeProvider)` created when the host
starts). One a background loop creates later may miss the move and wait for the next. Long polling's wait after a
failed poll runs on the same clock, so with a `FakeTimeProvider` it too lasts until the test moves the clock on.

### Stage a race

With the [Telegram lock](#one-update-at-a-time-and-background-work) on, a test can hold it to line updates and
background work up in an exact order, without sleeps:

```csharp
var hold = await bot.HoldLockAsync();         // every update and RunAsync now waits
var sending = nick.SendsAsync("/coffee");     // not awaited: it can't finish while the test holds the lock
await bot.WaitForLockWaitersAsync(1);         // the update is queued
var reminding = reminders.RemindAsync(nick.Chat.Id, CancellationToken.None);
await bot.WaitForLockWaitersAsync(2);         // and the reminder behind it

await hold.DisposeAsync();
await Task.WhenAll(sending, reminding);
```

- `WaitForLockWaitersAsync(count)` returns once at least `count` updates or `RunAsync` calls wait. After its timeout,
  `UpdateTimeout` by default, it fails naming `WaitingCount` and `IsHeld`.
- `HoldLockAsync` waits at most `UpdateTimeout` for the lock.
- Both throw when the app doesn't call `AddTelegramLock()`.

### Check and fail Telegram

| `bot.Api` | |
| --- | --- |
| `Calls` | Every Bot API call with its parameters. |
| `Mark()`, `CallsSince(mark)` | A point in `Calls`, and the calls after it. |
| `Sent<TRequest>()` | The requests as Telegram.Bot objects, e.g. `SendMessageRequest`; one per attempt. |
| `WaitForCallAsync(method, match?, after?, timeout?)` | Wait for a call the bot makes later, e.g. from a job. |
| `CommandMenu(scope?)` | The published command menu; the default scope when none is given. |
| `WebhookUrl` | The webhook the bot set. |
| `Fail(method, error, times?, chatId?)` | Makes Telegram refuse a method, for every chat or only one. |
| `FailNetwork(method, times?, chatId?)` | Makes a method's calls fail on the network (`RequestException`). |
| `TimeOut(method, times?, chatId?)` | Makes a method's calls time out (`RequestException`); nothing changes. |
| `LoseResponse(method, times?, chatId?)` | Makes Telegram do a call but lose its response (`RequestException`). |
| `FailDownload(fileId, error?, times?)` | Makes a file's downloads fail: refused with `error`, or broken off without. |
| `FailDownloads(error?, times?)` | The same for any file, after a file's own; `Fail("getFile", …)` fails before the download. |
| `UserIdOf(firstName)` | The Telegram id a test user gets, reserved before the host starts. |

```csharp
bot.Api.Fail("sendMessage", BotApiError.BotBlocked);                                 // every call
bot.Api.Fail("sendPhoto", BotApiError.TooManyRequests(1), times: 1);                 // only the next one
bot.Api.Fail("sendMessage", BotApiError.BotBlocked, chatId: anna.Chat.Id);           // Anna blocked the bot
bot.Api.FailNetwork("sendMessage", times: 1);                                        // the next one never arrives
bot.Api.TimeOut("sendMessage", times: 1);                                            // the next one times out

bot.Api.CommandMenu(new BotCommandScopeAllPrivateChats()).Should().NotBeEmpty();     // a menu for private chats

await bot.SendAsync(new Update { /* … */ });   // any raw update
```

`BotApiError.MessageCantBeDeleted` plays out Telegram's 48-hour delete limit, and `TestMessage.Ref` gives a message's
`TelegramMessageRef`.

A call the bot makes after the update was handled is waited for from a mark; typed requests are read without JSON:

```csharp
var mark = bot.Api.Mark();
await nick.SendsAsync("/import");                                // a job edits its notice later
await bot.Api.WaitForCallAsync("editMessageText", after: mark);
bot.Api.Sent<EditMessageTextRequest>().Last().Text.Should().Be("Imported 3 expenses");
```

The bot can write only to a chat Telegram knows: open it first with `PrivateChat` or `GroupChat` (a raw update's chat
counts too), also for messages the bot starts itself.

To fail a call made during startup, arrange the fake first:

```csharp
var api = new FakeBotApi();
api.Fail("setMyCommands", new BotApiError(500, "Internal Server Error"));

await using var bot = await TelegramTestHost.ForLongPollingAsync(
    services =>
        services.AddTelegramLongPollingReceiving(receiver => receiver.Token = "unused", typeof(StartCommand).Assembly),
    api
);
```

A method's first matching failure, from `Fail`, `FailNetwork`, `TimeOut` or `LoseResponse`, applies until its `times`
run out, then the next one does. A `chatId` for a method without a chat, such as `answerCallbackQuery`, is refused.

A lost response shows what a retry does: Telegram did the first call, so a bot that retries sends twice.

```csharp
bot.Api.LoseResponse("sendMessage", times: 1);   // Telegram posts it, the bot never hears back

await nick.SendsAsync("/pay 12");                 // the bot retries

nick.Messages.Count(x => x.Text == "Paid 12 EUR").Should().Be(2);
```

The fake answers like Telegram, with Telegram's own error texts, and supports:

- `getMe`, `getUpdates` and file downloads;
- `sendMessage`, `sendPhoto`, `sendDocument`, `sendVoice`, `sendMediaGroup`, `sendChatAction`;
- `forwardMessage`, `copyMessage`;
- `editMessageText`, `editMessageCaption`, `editMessageReplyMarkup`, `editMessageMedia`;
- `deleteMessage`, `deleteMessages`, `setMessageReaction`;
- `answerCallbackQuery`, `getFile`;
- `setWebhook`, `getWebhookInfo`, `deleteWebhook`;
- `getMyCommands`, `setMyCommands`.

Any other method fails the test, naming it. It enforces:

- `allowed_updates`, one list per bot: the types it asked for last, with `getUpdates` or `setWebhook`; an action of
  another type fails before anything changes;
- limits: text up to 4096 characters, captions up to 1024, answers up to 200, callback data of 1-64 bytes, and inline
  buttons that each do something; text is measured after parsing, in characters;
- cleaning and trimming of the text and captions the bot sends, entities included, as Telegram does;
- only chats Telegram knows;
- one answer per tap;
- "message is not modified";
- edits only of the bot's own messages, text edits only of text and caption edits only of files, and edits and
  deletions only of messages still there;
- replies only to messages still there, unless the bot allows sending without one;
- [group privacy](#groups-and-privacy), and admin rights to delete others' messages in a group;
- a chat whose user blocked the bot refuses its sends with 403;
- one reply keyboard or `ForceReply` per chat, kept off the message, and inline keyboards only in edits;
- downloads up to 20 MB.

Method names ignore case, as in the Bot API; `Calls` keeps each as the bot sent it.

It renders `parse_mode` (HTML, MarkdownV2 and legacy Markdown) as Telegram does, into plain text and entities, and
refuses bad markup with Telegram's error and its byte offset. Control characters become spaces, and only spaces and new
lines are trimmed, at the end and before the first entity. `TestMessage.Html` shows the formatting:

```csharp
await nick.SendsAsync("/total");
nick.LastMessage.Html.Should().Be("Total: <b>5</b>");
nick.LastMessage.Text.Should().Be("Total: 5");
```

The fake stores links as given, without Telegram's checks, doesn't repair overlapping entities, and leaves out
auto-detected links, mentions and hashtags, custom emoji and premium rules, `tg-time`, `text_mention` and checks of
explicit entities.

### Test a production app

**Heavy hosted services** the tests don't need, such as a model warm-up, a scanner or a poller, are removed by their
implementation type. Never `RemoveAll<IHostedService>()`: the bot's own polling loop is a hosted service too.

```csharp
services.Remove(services.Single(x =>
    x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(ModelWarmup)));
```

For an internal type you can't name, match on `x.ImplementationType?.Name == "ModelWarmup"`.

**The database:** point the app's connection string at a file of the test's own, so a test never writes to the
developer's real database, and delete it once the host is disposed. Keep connection pooling, as `Pooling=False` slows
every action that writes the history, and clear the pools before deleting:

```csharp
var path = Path.Combine(Path.GetTempPath(), $"budget-{Guid.NewGuid():N}.db");
var bot = await TelegramTestHost.ForLongPollingAsync<Program>(web =>
    web.UseSetting("ConnectionStrings:Database", $"Data Source={path}"));
try
{
    // … the test …
}
finally
{
    await bot.DisposeAsync();
    SqliteConnection.ClearAllPools();   // pooled connections keep the file open
    foreach (var file in new[] { path, path + "-wal", path + "-shm" })
    {
        File.Delete(file);   // no error if it isn't there
    }
}
```

**In-memory SQLite:** each `:memory:` connection opens its own empty database, so contexts in different scopes would
not see each other's data. Share one open connection across the bot's scopes, and replace the app's registration:

```csharp
var connection = new SqliteConnection("Data Source=:memory:");
connection.Open();   // the database lives as long as this connection

await using var bot = await TelegramTestHost.ForLongPollingAsync<Program>(web =>
    web.ConfigureTestServices(services =>
    {
        services.RemoveAll<DbContextOptions<BudgetContext>>();
        services.RemoveAll(typeof(IDbContextOptionsConfiguration<BudgetContext>));   // EF Core 9 and later
        services.AddDbContext<BudgetContext>(options => options.UseSqlite(connection));
    }));
```

This works on EF Core 8, 9 and 10, whatever provider the app uses. A plain `AddDbContext` with the connection
depends on the version, and the registration that loses is ignored without any error:

- on EF Core 9 and 10, the last one wins: register it after the app's own, inside `ConfigureTestServices` for a web
  app; registered before, the app's database is used. `ConfigureDbContext` after the app's own works too;
- on EF Core 8, the first one wins, so after the app's own it's ignored;
- when the app uses another provider, such as InMemory, `AddDbContext` or `ConfigureDbContext` after the app's own fails
  on EF Core 9 and 10 with "Services for database providers … have been registered in the service provider".

With the [EF Core history store](#ef-core), use a file instead: the history writes in the background at the same time,
and one `SqliteConnection` isn't thread-safe.

The shared open connection keeps the database across a restart on the same fake. Without replacing EF Core's
registrations, point the app's connection string elsewhere instead:
`web.UseSetting("ConnectionStrings:Database", "Data Source=…")`, as for a file above.

**Seed data or run an app service** through the bot's own container, in a scope as the app would:

```csharp
await using var scope = bot.Services.CreateAsyncScope();

var budgets = scope.ServiceProvider.GetRequiredService<BudgetContext>();
budgets.Limits.Add(new Limit("Groceries", 300));
await budgets.SaveChangesAsync();

await scope.ServiceProvider.GetRequiredService<MonthlyReport>().SendAsync(CancellationToken.None);
```

**A restart** is a second host on the same `FakeBotApi`, which keeps the chats, their messages and the command menu:

```csharp
var api = new FakeBotApi();
await using (var first = await TelegramTestHost.ForLongPollingAsync(services => services.AddBudgetBot(config), api))
{
    await first.PrivateChat("Nick").SendsAsync("/limit groceries 300");
}

await using var bot = await TelegramTestHost.ForLongPollingAsync(services => services.AddBudgetBot(config), api);
var nick = bot.PrivateChat("Nick");   // the same chat, as the bot left it
```

Dispose the first host before starting the second: a second host polling the same fake at once gets Telegram's 409, and
the older host's next action fails with it.

**One command per button:** Telegram takes one answer per tap, and a second fails with its own "query is too old and
response timeout expired or query ID is invalid" (`BotApiError.QueryTooOld`). When two commands claim the same button
both run, and the second answer fails the action, so give each button's data to exactly one command.
[Typed buttons](#buttons-with-typed-data) are checked for this at startup.

## Behind a hub

A hub is a service that owns the bot and answers each app as if it were the Bot API, so several apps share one bot. To an
app it stays Telegram: commands, buttons, conversations and component tests don't change. Point the bot at it with two
settings, the key the hub gave this app as `Token`, and the hub's address as `ApiBaseUrl`.

`AddTelegramHub` adds what a hub knows and Telegram doesn't:

```csharp
services.AddTelegramHub(hub =>
{
    hub.Title = "Питание";                   // its line in the hub's list of apps, and its name in the hub's messages
    hub.Site = "https://nutrition.example";
    hub.TakesSignInCodes = true;             // /start <prefix>-<code> reaches this app, from anyone
    hub.UnlistedCommands = ["password"];     // commands it answers that its menu doesn't list
});
```

The app's manifest goes to the hub on every start and every few minutes, so a hub that lost its file finds out again.
So do the receiver's webhook and commands, if the hub missed them or has forgotten them, and that repeat never drops
what's waiting, whatever `DropPendingUpdates` says.

**What reaches the app.** Every app shares one private chat with each person, so the hub decides who gets a message.
Buttons, replies and edits go to the app that sent the message; a command goes to the one app that has it; the rest
goes by two claims in the manifest, and what nobody takes gets one plain line from the hub:

```csharp
services.AddTelegramHub(hub =>
{
    hub.Title = "Книги";
    hub.ClaimPatterns = [@"^(?:[ab]\s*)?\d{1,5}$"];    // "12", "a12", "b 7": the whole text, trimmed
    hub.FallbackFor = HubFallback.Text | HubFallback.Photo; // what's left of these kinds, when no other app claims it
});
```

| | |
|---|---|
| `ClaimPatterns` | Whole-text regular expressions for plain text, run with `NonBacktracking \| CultureInvariant \| IgnoreCase`. At most 20, each up to 500 characters, as the hub takes; a pattern past those or one that engine can't compile fails the start. A match beats any fallback. |
| `FallbackFor` | `Text` (not starting with `/`), `Voice`, `Photo`, `Document`. Declare a kind only when the app answers it for real, not with a hint: the hub has its own line for what no app takes. |

Two apps claiming the same text or the same kind leave it to the hub's line, so keep each claim narrow. A reply goes to
the app that sent the replied-to message only when that app would take the reply by itself, by command, pattern or
fallback.

**`ITelegramHub`** has the app's people and its sign-in links:

| | |
|---|---|
| `People`, `FindPerson(id)` | The latest copy of who the hub lists for this app, read every five minutes. It stays while the hub is down. |
| `KnowsPeople` | Whether a list with anyone on it has arrived since the app started. Start waits up to 30 seconds for one. Until then, keep signed-in people signed in and refuse new sign-ins. |
| `SignInLinkAsync(code)` | `https://t.me/<bot>?start=<prefix>-<code>`. The hub takes the prefix off, so the app's `/start` command gets the plain code. |

### Calling another app with a pass

Apps behind one hub call each other inside their network with **passes**: short-lived tokens the hub signs, naming the
caller (from its key), the callee and the scopes the caller was granted there. Nobody makes or copies a key. The callee
declares what can be granted, the hub's env grants it (`Hub__Grants__<caller>__<callee>=<scopes>`), and each route asks
for its own scope.

**The callee** declares its scopes in its manifest, adds the scheme, and puts a scope on each route:

```csharp
services.AddTelegramHub(hub =>
{
    hub.Title = "Expenses";
    hub.Scopes = [new("credits:read", "Поступления"), new("spending:read", "Траты по людям")];
});

services.AddAuthentication().AddHubPasses();   // checks passes; Bladehero.Telegram.Platform.Receiving.Background
services.AddAuthorization();

app.MapGet("/internal/income/credits", ReadCredits).RequireHubScope("credits:read");
app.MapGroup("/internal/income").RequireHubScope("credits:read");         // or a whole group; both are required

// Inside one route that does several things, such as an MCP tool:
if (!http.User.HasHubScope("spending:read")) { /* refuse, naming the scope */ }
```

A pass counts only on a request that didn't come through the edge: one with `X-Forwarded-For`, `X-Original-For` or
`Forwarded`, or for the host of the app's `Site` (or `PublicHosts`), is refused before anything else. The headers are
noted as the request arrives, so a forwarded-headers middleware that takes them away changes nothing. Then `alg` must be `ES256`, `kid`
one of the hub's keys, the signature good, `iss` the hub, `aud` this app's slug (from its key), and the time within 30
seconds of `nbf` and `exp`. The principal carries what an app's key gives: `client_id` (a fixed UUID per caller,
`HubPassDefaults.ClientIdOf(slug)`, or one from `ClientIds`), `client_name`, a `scope` claim per scope, and `hub_app`, the
caller's slug. Anything on the header that isn't shaped like a pass (three dot-separated parts) is left to the app's other
schemes, so its own keys keep working beside passes under one policy:
`policy.AddAuthenticationSchemes(HubPassDefaults.Scheme, "ApiKey")`. The hub's keys are read from `/hub/keys` at its
address at the start, every hour, and for a key id not seen yet; while the hub is down the last ones serve, with one
warning per outage. A bot whose `ApiBaseUrl` is blank or Telegram's isn't behind a hub: no keys are read, and no pass
is taken.

**The caller** puts passes on a named client, one per audience, or asks for them itself:

```csharp
services.AddHttpClient("expenses", c => c.BaseAddress = new("http://familybudget:8080")).AddHubPass("familybudget");
services.AddHttpClient("nutrition", c => c.BaseAddress = new("http://nutrition:8080")).AddHubPass("nutrition");

// Or for a client that sets its own header, such as an MCP session:
services.AddTelegramHubPasses();
var pass = await passes.GetAsync("familybudget", cancellationToken: token);   // ITelegramHubPasses
```

A pass is kept per audience and renewed five minutes before its end. With the hub down, the last one serves while it's
good, and the hub isn't asked again for 30 s after a failed renewal; after that a request fails with
`TelegramHubPassUnavailableException`, an `HttpRequestException`, before it is sent.

**In component tests** the fake Telegram is the hub too: `Api.GrantHubPass("familybudget", "credits:read")` and
`Api.HubSlug = "income"` for a caller; `Api.IssueHubPass("income", "familybudget", "credits:read")` for a request to a
callee, whose keys `TelegramTestHost` serves from the fake. A callee whose test token isn't a hub key sets its slug:
`services.Configure<HubPassOptions>(HubPassDefaults.Scheme, o => o.Audience = "familybudget")`.

### Passes for a person

A **delegate** app (Home, which connects a person's Claude to the apps they use) gets passes that act for one person
through one of their connections: `sub` is the delegate, and the pass adds `person` (their Telegram id) and `cnx` (`id`,
`name`). The hub gives one only to an app in its `Hub__Delegates`, only for a person on its list who may use both the
delegate and the callee, with the scopes that are in the owner's cap (`Hub__Grants__home__<callee>`), in the callee's
scopes for people, and in what was asked. A delegate gets no pass for itself, and no other app gets one for a person.

**The callee** marks the scopes a person may grant, and turns a person pass into the principal that person's own key
would give, so every tool and scope check works unchanged:

```csharp
services.AddTelegramHub(hub => hub.Scopes =
[
    new("people:read", "Люди"),                                   // for apps only, as before
    new("read", "Видеть тренировки", ForPeople: true),             // a person may grant it through Home
    new("workouts:write", "Записывать тренировки", ForPeople: true),
]);

services.AddAuthentication().AddHubPasses(o => o.People = async (person, cancellationToken) =>
{
    // person.TelegramId, person.Via ("home"), person.ConnectionId (fixed: HubPassDefaults.ConnectionIdOf("home", cnx)),
    // person.ConnectionName, person.Scopes (cut to this app's ForPeople scopes), person.Services (the request's)
    var users = person.Services.GetRequiredService<Users>();
    var user = await users.FindOrAdmitAsync(person.TelegramId, cancellationToken);
    return user is null ? null : KeyPrincipal(person.ConnectionId, person.ConnectionName, user, person.Scopes);
});
```

- **Only with the callback.** Without `People`, a person pass is refused, as before 10.8.
- **Only on `/mcp`** (`PeoplePaths`, each with what's below it). Anywhere else, `/internal/*`, `/api/*`, is 401, and a
  `RequireHubScope` route is never open to one (403): a person reads what their MCP key reads, never an app's feed.
- **Only from a delegate** (`Delegates`, `["home"]` by default), checked again here. A delegate's pass naming no person
  is refused everywhere.
- **Scopes are cut here too**, to the ones marked `ForPeople`; nothing left is 401. The callback returning `null` (a
  person the app won't admit) is 401.
- **The principal** is the callback's, plus `hub_person` and `hub_via`, without any `hub_*` claim of its own and without
  a `scope` claim outside `person.Scopes`. It has no `hub_app`, so `HasHubScope` is false and code that tells passes
  from keys by `HubApp()` treats it as a key. `User.HubPerson()` and `User.HubVia()` read the two.
- The connection's id is the same everywhere for the same connection, so a client's retry with the same request id
  answers the first save, and a renamed connection keeps what it wrote.

**The delegate** asks through `ITelegramHubPersonPasses`, registered by `AddTelegramHubPasses()`:

```csharp
var apps = await people.GetAppsAsync(telegramId, token);         // getHubApps: slug, title, site, scopes for people
var connection = new TelegramHubPersonConnection(id, "Claude · Ник");
var pass = await people.GetAsync("gym", telegramId, connection, ["read", "workouts:write"], token);
people.Forget(connection.Id);                                      // when the connection is deleted
```

A person pass is kept per person, connection, audience and scopes asked, so one person's is never handed out for
another, and renewed five minutes before its end. While the hub is down the last one serves; when the hub refuses (the
person was taken off that app, the cap went), the kept one is dropped at once and the call fails with
`TelegramHubPassUnavailableException`. `GetAppsAsync` isn't cached.

**In component tests:** `Api.IssuePersonPass("home", "gym", 123, new(id, "Claude · Ник"), "read")` for a request to a
callee; for the delegate, `Api.HubSlug = "home"`, `Api.GrantPersonPass(123, "gym", "read")` and
`Api.DescribeHubApp("gym", "Gym", "https://gym.example", scopes)`. `Api.HubDelegates` is `["home"]` by default; with
`HubSlug` outside it, the fake refuses a person as the hub does.

### One sign-in through a delegate

A person signed in at the delegate (Family) is signed in to the app too, by one redirect hop: inside Family's frame
the app's sign-in page starts it by itself, and opened directly it is a «Войти через Family» link beside QR.

```csharp
services.AddDelegateSignIn(configuration.GetSection("DelegateSignIn"));   // Receiving.Background

app.MapDelegateSignIn(
    signIn: async (person, http, cancellationToken) =>
    {
        // person.TelegramId, person.Via ("home"): check the app's own list, name the person from it, and sign them
        // in with the cookie a QR sign-in gives.
        if (!telegram.Allows(person.TelegramId)) return false;
        await http.SignInPersonAsync(/* … */);
        return true;
    },
    signOut: http => http.SignOutPersonAsync()
);
```

| Setting (`DelegateSignIn:`) | |
|---|---|
| `Site` | The delegate's public origin, `https://family.dermenzhi.dev`: the browser goes there |
| `Url` | The delegate inside the network, `http://family:8080`: codes are redeemed there |
| `Delegate` | The delegate's hub slug, `home` |
| `StateLifetime` | How long a started sign-in may take: 10 minutes, the most |
| `App` | This app's hub slug: the slug in the bot's token unless set |

Both URLs blank is off (`DelegateSignInOptions.IsOn`); one alone stops the start. An app without a bot (no hub key) has
it off whatever the settings say, and still builds, so it may call `AddDelegateSignIn` either way. The hub grants the
scope: `Hub__Grants__<app>__home=signin`. The routes, all open (`DelegateSignIn` has the paths and names):

- `GET /api/auth/family?return=/path` keeps a fresh 32-byte state and the return path in `__Host-<app>-family`
  (Data Protection, HttpOnly, Secure, `SameSite=Lax`, 10 minutes) and answers 302 to
  `<Site>/sso/authorize?app=<slug>&state=<state>`. A return path that doesn't start with one `/`, holds `//`, a
  backslash or a control character, is 2048 characters or more, leaves the origin, or is `/login` or under `/api`
  becomes `/`.
- `GET /api/auth/family/callback?code=…&state=…` reads and deletes the cookie, compares the state in fixed time,
  redeems the code (`POST <Url>/internal/sso/redeem {code, state}` with the app's hub pass for `home`, no redirects, no
  proxy, 5 s), calls `signIn` with the person, and answers 302 to the return path. Any failure, an `error` from the
  delegate or `false` from `signIn` included, is 302 to `/login?family=failed`, which never starts the hop by itself.
  One address (an IPv6 one by its /64) gets 20 callbacks a minute (`DelegateSignIn.CallbacksPerMinute`), counted by the
  route itself; past that it is the same 302, with no redeem.
- `GET /api/auth/family/signout` takes only a `Referer` (or `Origin`) on the delegate's `Site` and, from a browser that
  sends `Sec-Fetch-*`, `Sec-Fetch-Site: same-site` or `same-origin` with `Sec-Fetch-Dest: iframe` (else 403), calls
  `signOut` and answers 200 with an empty page: Family's «Выйти» loads it in a hidden frame
  (`referrerpolicy="strict-origin"`).

The return path goes back escaped (`/exercise/%D0%96%D0%B8%D0%BC`), as a `Location` must be ASCII. Logs name the
outcome, never a code or a state, and `AddDelegateSignIn` keeps ASP.NET Core's request lines
(`Microsoft.AspNetCore.Hosting.Diagnostics`, which write the callback's URL with its code and state) at Warning,
whatever the app's logging configuration says.

**In component tests** `TelegramTestHost` sends the redeem to the fake: take the `state` from the start's redirect,
then `Api.IssueSignInCode(person, state)` gives a code it redeems once, for that state, with the pass it grants the app
(`signin` at `home`). A callee whose test token isn't a hub key sets `DelegateSignIn:App`.

## Samples

- [`Sandbox`](src/Bladehero.Telegram.Platform.Sandbox): a long-polling coffee shop, composed in one `AddCoffeeShop` that
  Program and the tests share. It shows:
  - `/start` answered by three commands in turn, by [priority](#priorities);
  - the [`[BotCommand]` menu](#command-menu), and a `/help` listing it from `IBotCommandMenu`;
  - a loyalty club of [known users](#known-users), resolved by user id and seeded from `CoffeeShop:Members`: `/join`,
    `/leave`, `/redeem 10` with arguments, and a `/points` card sent fresh to the bottom through
    [`ITelegramMessages`](#change-messages-later), found again from the chat's history rather than kept in memory,
    updated in place by a tap and removed by Close, with [typed](#buttons-with-typed-data) buttons whose `CheckAsync`
    refuses anyone but the card's owner;
  - receipts for points: photos, PDFs, and photo and PDF albums read by a stand-in for an AI reader, too-big and
    unsupported files turned down, and `/history` sending a CSV file; the receipt and album buttons are typed, with the
    same owner check;
  - a `/coffee` [conversation](#conversations), which a voice message can start too, through a stand-in for a
    transcriber, and whose cup name the customer can fix by editing their message; its buttons are
    [bound](#buttons-bound-to-a-conversation) to the order, so only its customer can use them, and only while it is in
    progress;
  - stale, foreign and double-tapped buttons: an earlier order's, another member's card, a receipt taken already, and
    a tap from a view that missed an edit;
  - a barista telling each customer when their coffee is ready, [sent on its own](#sending-on-your-own) through
    `ITelegramMessages`, on the clock of an injected `TimeProvider`;
  - an [error handler](#errors-and-the-httpclient) that apologises in the chat, even to someone who blocked the bot;
  - a greeting when the bot is added to a group, next to a logger of `MyChatMember` updates;
  - a coffee order in a group, where the bot is made an admin to hear the typed cup names, and a test of what a bot
    without admin rights misses under [group privacy](#groups-and-privacy);
  - the chat's [history](#history) in memory, with `/recent` listing what just happened, and tests that follow a tap
    to everything it caused;
  - component tests of restarts on the same fake with and without a shared conversation store, members seeded with
    `UserIdOf` before the host starts, Telegram refusing calls to one chat or asking the bot to slow down, and a
    `FakeTimeProvider` moving the barista's clock on. The stand-ins are registered after `AddCoffeeShop`, in place of
    its disabled defaults.
- [`Sandbox.Webhook`](src/Bladehero.Telegram.Platform.Sandbox.Webhook): an ASP.NET Core app that receives by webhook
  when `Telegram:BaseUrl` is set and by long polling otherwise, with every scenario tested in both modes. It shows:
  - an echo of plain text with a [typed](#buttons-with-typed-data) Louder button next to an Again button with
    hand-written data;
  - `/translate` through an `ITranslator` that the tests [replace](#configure-the-app-under-test) with
    `ConfigureTestServices`;
  - a photo sent back by its file id, without uploading it again;
  - a `/remember` [conversation](#conversations), with `/recall`, whose prompt has a Cancel
    [bound](#buttons-bound-to-a-conversation) to it, so a second tap at once, or one after the note is saved, is told
    the button is no longer active;
  - the [command menu](#command-menu), and a webhook guarded by its secret token.

Their component tests live in `tests/`. To run a sample against Telegram:

```sh
cd src/Bladehero.Telegram.Platform.Sandbox
dotnet user-secrets set "TelegramReceiverConfiguration:Token" "123456:ABC-DEF..."
dotnet run
```

Set `CoffeeShop:Demo` to `true` (e.g. in user secrets) to try receipts and voice orders in Telegram without an AI
service.

`Sandbox.Webhook` reads `Telegram:Token`, and for a webhook also `Telegram:BaseUrl`, `Telegram:UpdateEndpoint` and,
optionally, `Telegram:SecretToken`.

## Upgrading

### From 10.0.x

- `ITelegramUserResolver<TUser>.ResolveAsync(chatId, token)` is now `ResolveAsync(chatId, userId, token)`. Resolve by
  `chatId` to keep the old behaviour.
- Known-user commands get their resolver from the container:
  `class X(ITelegramUserResolver<User> users) : KnownUserCommand<User>(users)` becomes
  `class X : KnownUserMessageCommand<User>`. Test them through `TelegramTestHost` rather than building them by hand.
- A hand-written base that parses callback data and resolves the user, such as a
  `ParsedCallbackQueryCommand<TUser, TParsed>`, becomes `KnownUserCallbackQueryCommand<TUser, TData>` overriding
  `Parse`, or a `[ButtonData]` type with no `Parse` at all. Checks that need the user go in `CheckAsync`. Cards already
  sent keep their old data. Its prefix isn't registered, so a tap on one gets no answer at all. Keep accepting it while
  those cards can be tapped: `protected override TData? Parse(string data) => base.Parse(data) ?? Legacy(data);`.
- Behaviour since 10.0.x:
  - `IsCommand` ends a command at any whitespace.
  - An unset `AllowedUpdates` asks for Telegram's default explicitly.
  - The default error handler logs every error.
  - The webhook answers 200 once handling has started.
  - An `ITelegramBotClient` the app registers is used.
  - Long polling deletes an active webhook at startup.

### To 10.2

- `KnownUserCommand<TUser>` is renamed `KnownUserMessageCommand<TUser>`, next to
  `KnownUserCallbackQueryCommand<TUser, TData>`.
- `CallbackQueryCommand<TData>.Parse` is no longer abstract. Overrides keep working; a command for a type without
  `[ButtonData]` that forgets it now fails at startup, not at compile time.
- New hooks: `CheckAsync`, `RejectedAsync` and `AcceptsAsync`. An existing method with the same signature gets warning
  CS0114; rename it or make it an override.
- Startup fails when a known-user command's resolver isn't registered. Before, every update failed.
- Taps on typed buttons that no command takes are answered. Hand-written data is untouched.
- Test users have Telegram-sized ids.
- `ConversationState` has a new `Id`, and `IConversation` a default `Key` member. A custom store must persist `Id` to
  use bound buttons.
- Taps on bound buttons are checked before steps run: someone else's gets "That button isn't yours.", and a finished
  run's gets "That button is no longer active." A step no longer sees a typed button that isn't bound.
- A custom `ITelegramCommandExecutor` makes none of these checks.
- A `ParallelCount` below 1, or a webhook `BaseUrl` that isn't an absolute http or https URL, now fails startup.
- Two hosts polling one `FakeBotApi` at once get Telegram's 409.
- Updates are handled inside a log scope carrying `TelegramUpdateId`.
- `TapsAsync(button, on, asShown: true)` replaces hand-built stale taps. Such a tap should carry the message as it now
  stands, not the snapshot.
- `BotApiError.QueryTooOld` names Telegram's refusal of a second answer to a tap.
- Inside an update, `IsCommand` and `ArgumentsOf` no longer take `/cmd@other_bot`. A bot makes one `getMe` at startup,
  visible in `Api.Calls`.
- In the fake, groups have privacy mode on. Make the bot an admin, reply to it, or set `PrivacyMode = false`; plain text
  from group members no longer reaches a non-admin bot.
- `bot_command` entities follow Telegram's rules anywhere in the text.
- `UserIdOf`, `PrivateChat` and `Member` take optional details.
- Deleting another user's message in a group needs the bot to be an admin.
- `IsCommand` ends a command where Telegram does: `/last.` and `/last-10` are `/last`, and `/last@ab` isn't a command.
- The fake renders `parse_mode`: a test that asserted raw markup now asserts the rendered text, or `TestMessage.Html`.
- Refusals now match Telegram for text of only spaces, new lines or invisible characters (`text must be non-empty`),
  caption edits (`MEDIA_CAPTION_TOO_LONG`) and text-only inline buttons (`not allowed`).
- Photos have four sizes.

### To 10.3

- History is new and off until `AddTelegramHistory`; without it nothing changes.
- New: `ITelegramMessages` sends, shows, replaces and deletes the bot's messages by a storable `TelegramMessageRef`,
  with Telegram's edit and delete rules built in; `AddTelegramBot` registers it.
- `ITelegramSender` is removed: use `ITelegramMessages.SendAsync`, which returns a `TelegramMessageRef` rather than the
  `Message`; for the full `Message`, call `ITelegramBotClient.SendMessage`. `SendAsync`'s parameters differ:
  `replyMarkup` comes before `parseMode`, and the token is `token:`.
- `Bladehero.Telegram.Platform.Receiving` now depends on `Bladehero.Telegram.Platform`.
- With history on, the container's `ITelegramBotClient` is a recording wrapper, not a `TelegramBotClient`: inject the
  interface, don't cast. Register your own client before `AddTelegramHistory`, or startup fails; a test that replaces
  the client calls `AddTelegramHistory()` again after it.
- With history on, the bot's client is built at startup, so a malformed token fails the start.
- In component tests with history, each action also waits for the bot's calls in flight and until the history is
  written.

### To 10.4

- New: `Bladehero.Telegram.Platform.Conversations.EntityFrameworkCore` keeps conversations in your database.
- `AddTelegramConversations()` is public and returns a builder to pick the store; the receiving setups still call it.

### To 10.5

- New: [`AddTelegramLock()`](#one-update-at-a-time-and-background-work) and `ITelegramLock`, to run background work
  one at a time with the updates. It's off until the app calls it, so nothing changes otherwise.
- New in component tests: [`HoldLockAsync` and `WaitForLockWaitersAsync`](#stage-a-race).

### To 10.7

- New: [passes between apps behind a hub](#calling-another-app-with-a-pass): `AddHubPass` and `ITelegramHubPasses` for a
  caller, `AddHubPasses` and `RequireHubScope` for a callee, and `TelegramHubConfiguration.Scopes` in the manifest. A hub
  without passes answers `getHubPass` with an error, which a caller gets as `TelegramHubPassUnavailableException`.
- `Bladehero.Telegram.Platform` now depends on `Microsoft.Extensions.Http`.
- The manifest always carries `scopes`, empty unless set; a hub older than passes ignores it.
- New: [`ClaimPatterns` and `FallbackFor`](#behind-a-hub) in the manifest, for a hub that keeps every app in one chat.
  Both are sent always, empty unless set; an older hub ignores them.

### To 10.8

- New: [passes for a person](#passes-for-a-person). `TelegramHubScope` gains `ForPeople` (sent as `people`, left out
  when false, so a manifest without it is the one sent before). A callee opts in with `HubPassOptions.People`; until it
  does, person passes are refused as before. A delegate gets `ITelegramHubPersonPasses` from `AddTelegramHubPasses()`.
- A hub pass from a delegate (`HubPassOptions.Delegates`, `home` by default) that names no person is now refused.

### To 10.9

- New: [one sign-in through a delegate](#one-sign-in-through-a-delegate): `AddDelegateSignIn` and `MapDelegateSignIn`,
  off until `DelegateSignIn:Site` and `Url` are set and always without a bot, and `FakeBotApi.IssueSignInCode` for
  tests. Nothing changes for an app that doesn't call them.

## License

[MIT](LICENSE)
