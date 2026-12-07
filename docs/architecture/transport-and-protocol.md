# Transport and Protocol Layer

The transport and protocol layer is the lowest-level subsystem in Motus. It owns the connection to the browser, serializes and deserializes protocol messages, and routes responses and events to their respective awaiters. Everything above this layer (the engine, page, and element APIs) calls `IMotusSession` and never touches raw JSON or transport frames directly.

Two concrete transports exist: `CdpTransport` for Chromium-family browsers using the Chrome DevTools Protocol, and `BiDiTransport` for Firefox using the WebDriver BiDi protocol. Both share the same `ICdpSocket` abstraction for byte-level I/O, and both expose the same `IMotusSession` interface to the engine layer, so the rest of Motus does not need to branch on transport type at runtime. `ICdpSocket` has two implementations: `CdpSocket` over a WebSocket, and `CdpPipeSocket` over a pair of pipes to a browser Motus started.

---

## Communication Design

Motus talks to the browser directly, with no proxy, relay, or WebDriver HTTP server in the path. Which channel it uses depends on where the browser came from.

**A Chromium browser Motus started on Unix is driven over a pipe.** `--remote-debugging-pipe` tells the browser to read commands on file descriptor 3 and write on 4, and Motus keeps those two open for the lifetime of the browser. The pipe is preferred because it carries a liveness signal a port does not: the browser exits when its end closes, so it cannot outlive the process that started it, even when that process is killed outright.

**Everything else is driven over a WebSocket.** Chrome exposes a CDP WebSocket endpoint when launched with `--remote-debugging-port`; Firefox exposes a BiDi WebSocket endpoint on the same port. Motus opens a single `ClientWebSocket` to that endpoint and keeps it open for the lifetime of the browser instance. This is the channel for a browser Motus attached to rather than started, for Firefox, and for a Chromium browser on Windows, where a child cannot be handed arbitrary descriptors.

Either way:

- There is no HTTP round-trip per command. Latency is bounded by serialization and a single message pair.
- All multiplexing of pages and workers onto the single connection is handled in-process by the transport layer via session IDs (CDP) or browsing context IDs (BiDi).
- The transport is solely responsible for detecting disconnect. When the browser goes without a clean close, the receive loop catches the resulting exception, faults all pending command awaiters, and raises the `Disconnected` event.

---

## CDP Transport

### CdpSocket

`CdpSocket` wraps `ClientWebSocket` and handles low-level frame assembly. CDP messages can be arbitrarily large (base64-encoded screenshots are common), so a single logical message may span multiple WebSocket frames. `CdpSocket` reassembles these before returning a contiguous `ReadOnlyMemory<byte>` to the caller.

Buffer management uses `ArrayPool<byte>.Shared` to avoid per-receive allocations. The receive buffer starts at 16 KB. When a frame would overflow the current buffer, `CdpSocket` rents a buffer twice the current size, copies the already-received bytes into the new buffer, and returns the old one to the pool. The loop continues until `result.EndOfMessage` is true, at which point the complete message is returned. On disposal, the buffer is returned to the pool and a best-effort graceful WebSocket close is attempted with a 5-second timeout.

A `WebSocketMessageType.Close` frame from the browser results in `ReadOnlyMemory<byte>.Empty` being returned, which the receive loop in `CdpTransport` treats as a clean disconnect signal.

### CdpPipeSocket

`CdpPipeSocket` is the other implementation of `ICdpSocket`, used for a browser Motus started on Unix. It writes to the browser's descriptor 3 and reads from its descriptor 4, and frames every message as a JSON document followed by a single NUL byte in both directions.

Nothing else marks where one message ends, so the read side buffers. A read is sized for throughput rather than for message boundaries: it routinely stops part way through a document and routinely carries the beginning of the next one. Bytes past the end of the message just handed out are kept and scanned again when the next read adds to them, and the message itself is copied into a buffer of its own so that shuffling the leftovers along cannot rewrite something the caller is still reading. Both buffers come from `ArrayPool<byte>.Shared` and grow by doubling.

There is nothing to connect: the pipes are open before the socket wrapping them exists, so the launcher calls `CdpTransport.Start` rather than `ConnectAsync`. A read of zero bytes means the browser closed its end, and is reported as an empty message, which the receive loop treats the same as a clean WebSocket close.

### CdpTransport

`CdpTransport` is the coordinator. It owns the receive loop, maps outbound command IDs to awaiting callers, and dispatches inbound events to typed channels.

**Request/response correlation.** Every outbound command is assigned a monotonically incrementing integer ID via `Interlocked.Increment`. A `TaskCompletionSource<JsonElement>` is stored in a `ConcurrentDictionary<int, TaskCompletionSource<JsonElement>>` keyed by that ID. When the receive loop sees an inbound message with a matching `id` field, it resolves the TCS with the result or faults it with a `CdpProtocolException`. The entry is removed from the dictionary in both paths.

**Command timeout.** Every call to `SendRawAsync` creates a linked `CancellationTokenSource` that always cancels after 60 seconds, regardless of whether the caller passes `CancellationToken.None`. This prevents indefinite hangs if Chrome becomes unresponsive without closing the WebSocket. If the linked token fires, the TCS is cancelled through the cancellation registration and the pending entry is cleaned up in the `finally` block.

**Slow-motion mode.** An optional `slowMo` `TimeSpan` can be injected at construction time. When non-zero, `SendRawAsync` delays by that duration (respecting the effective cancellation token) before serializing and sending the command. This is used for visual debugging and test stability. `BiDiTransport` has no such delay, so `SlowMo` has no effect on Firefox.

**Event dispatch.** Inbound messages without an `id` field are treated as events. Events are keyed by the composite string `"Domain.eventName|sessionId"` (empty string for the browser-level session). `CdpTransport` holds a `ConcurrentDictionary<string, Channel<RawCdpEvent>>` of unbounded channels. When an event arrives, the matching channel's writer calls `TryWrite` with a `RawCdpEvent` containing the raw `JsonElement` params and the session ID. Channels are created on demand via `GetOrCreateEventChannel` and are completed and removed when a session is disposed via `RemoveChannelsForSession`.

**Disconnect handling.** The receive loop has three termination paths:

- Clean disconnect: `ReceiveAsync` returns an empty buffer. All pending TCSes are faulted with `CdpDisconnectedException`, all channels are completed, and `Disconnected` is raised with a `null` exception.
- Unexpected exception: All pending TCSes are faulted with a wrapping `CdpDisconnectedException`, all channels are completed, and `Disconnected` is raised with the exception.
- Normal shutdown via `DisposeAsync`: The `CancellationTokenSource` is cancelled, the receive loop exits via `OperationCanceledException`, and `DisposeAsync` then faults any remaining pending TCSes with `ObjectDisposedException` and completes all channels.

### Protocol log

Both transports take an optional `ProtocolLog`, which `MotusLauncher` opens when `LaunchOptions.ProtocolLog`, `ConnectOptions.ProtocolLog` or the `MOTUS_PROTOCOL_LOG` environment variable asks for one. A transport with no log holds `null` and pays one null check per message, with no formatting and no allocation. The format and the redaction rules are covered in [Troubleshooting with the protocol log](../guides/configuration.md#troubleshooting-with-the-protocol-log).

The hooks sit at the two places every message passes through:

- **Send.** `SendRawAsync` formats the params before it takes the send lock, so concurrent senders do not queue behind each other's formatting. Inside the lock, immediately before `SendAsync`, it records the command in the log's own table of pending commands and queues its line. A pipe or a fake socket can hand the response back before `SendAsync` returns, so a line written after the send could appear below its own response; written inside the lock and before the send, the order of command lines is the order on the wire and every command precedes its response. A send whose lock wait is cancelled never reached the wire and is not logged.
- **Receive.** The receive loop logs each message after parsing the envelope and before dispatching it, so events and responses keep the order in which the browser sent them. Events are logged whether or not a channel is subscribed. A response takes its method, session and start time from the log's table. A message that fails to parse is logged as malformed before it is dropped.

A command that ends without its response being logged, because its caller cancelled, its 60-second timeout fired or the connection went first, is logged from the `finally` block of `SendRawAsync`. A disconnect is logged where the receive loop observes it, and `DisposeAsync` releases the log last, after every pending command has been faulted, so everything the connection logged on its way down is written before its file closes.

Lines are not written on the transport's threads. Each destination is a `ProtocolLogSink` with an unbounded channel and a single writer task that flushes whenever the channel runs dry. File and standard error sinks are shared across the process and reference counted, keyed by the file's full path: every connection logging to a path holds a reference, the last to release it drains the channel and closes the file, and each connection's lines carry a tag of their own (`c1`, `c2`, ...). A file sink gathers what it drains into one buffer and hands it to `ProtocolLogFile`, which appends it under a named mutex derived from the file's full path, at the file's current length. `FileMode.Append` alone would not do: .NET seeks to the end once and then writes at an offset of its own, so two handles on one file, in two processes or in one process while a released sink is still draining, would write over each other. A `Sink` callback gets a sink of its own per connection. A failure to open a file, or an exception from a callback, is reported once on standard error and never reaches the transport.

Payloads are formatted by walking the `JsonElement` with a `Utf8JsonWriter`, which keeps the formatter free of reflection and safe for NativeAOT.

### CdpSession

`CdpSession` is the typed wrapper that the engine layer calls. It holds a reference to `CdpTransport` and an optional `SessionId` string (null for the browser-level session, a CDP target session ID for pages and workers).

The `SendAsync` overloads accept `JsonTypeInfo<T>` from `CdpJsonContext.Default` for both the command params and the response type. This is required for NativeAOT compatibility; see the NativeAOT section below. The params are serialized to `JsonElement`, passed to `CdpTransport.SendRawAsync`, and the resulting `JsonElement` is deserialized into the response type. Transport-internal exceptions (`CdpProtocolException`, `CdpDisconnectedException`) are translated to the public `MotusProtocolException` and `MotusTargetClosedException` types before propagating.

Event subscriptions are surfaced as `IAsyncEnumerable<TEvent>` via `SubscribeAsync`. The channel key is built as `"{eventKey}|{sessionId}"` where `sessionId` is the empty string for the browser-level session. The raw `JsonElement` params from each `RawCdpEvent` are deserialized using the provided `JsonTypeInfo<TEvent>` as each item is yielded.

Properties are serialized and deserialized using `[property: JsonPropertyName("...")]` on all generated record parameters. The `CdpCommandEnvelope` sent over the wire always carries `id`, `method`, `params`, and an optional `sessionId` field.

### Flattened sessions, and a session per target

Every session runs over the one WebSocket. `Target.attachToTarget` and `Target.setAutoAttach` are always sent with `flatten: true`, so the browser reports a new target's messages on the same connection tagged with a `sessionId`, rather than requiring a nested `Target.sendMessageToTarget` wrapper. The session is a routing key, not a second socket.

`CdpSessionRegistry` holds one `CdpSession` per session ID, plus the browser-level session whose ID is null. Sessions are created when a target is attached and removed when it detaches, at which point `RemoveChannelsForSession` completes and drops that session's event channels.

Three kinds of target get a session of their own:

- **A page.** Created explicitly by `Target.createTarget` plus `Target.attachToTarget`, or found during adoption when connecting to a running browser.
- **A frame the browser renders in its own process.** Reported through `Target.attachedToTarget` with a target type of `iframe`. For such a frame the target ID **is** the frame ID, which is what lets the child entry the parent already reported and the separately attached target be recognized as one frame rather than two.
- **Anything else the browser auto-attaches**, such as workers. Nothing tracks these today.

**Auto-attach is armed per session, not once.** `Target.setAutoAttach` covers one level, so it is sent on the page's session and again on every frame session adopted through it. Without the re-arm, a frame inside an out-of-process frame is never reported at all, and two levels is an ordinary page rather than an exotic one.

**Each session needs its own event pump.** Event channels are keyed by `"Domain.eventName|sessionId"`, so a subscription on the page session never sees a frame target's events. Adopting a frame target therefore starts a second pump on the new session for frame lifecycle, execution contexts, console output, uncaught exceptions, and nested attach and detach. Console output and page errors from those frames are forwarded to the owning page, which is why an out-of-process frame's `console.log` still reaches `IPage.Console`.

**Execution context IDs are numbered per session.** Two renderers will both hand out context 1, so the map from context to frame is keyed by session and context together. A frame's context ID is only meaningful on the session that owns that frame, and every call site pairs the two.

**A frame's context ID is replaced on every navigation.** `Runtime.executionContextCreated` records the main world of the frame named in its `auxData` (an isolated world, with `isDefault: false`, never replaces it), `Runtime.executionContextDestroyed` drops the entry with that ID from the session that reported it, and `Runtime.executionContextsCleared` drops every entry that session reported. The three are read from one channel per session, so a navigation's teardown is always handled before the context that replaces it. They do not share a channel with `Page.loadEventFired`, so a navigation can complete while the old context is still recorded or before the new one is. Commands that name a context cover both cases. A frame with nothing recorded waits for its next context, bounded by the caller's timeout or 30 seconds, and fails at once with `MotusTargetClosedException` if the frame is detached or the page closes; the main frame instead leaves the ID out, which the browser resolves to the main frame's current main world. A command refused with "Cannot find context with specified id" is sent once more against whatever has been recorded since. The browser looks the context up before running anything, so the refused attempt never ran and the retry cannot run a script twice. BiDi has no counterpart: script there is addressed to a browsing context and runs in whatever realm it currently holds, so there is no ID to track or wait for.

### Routing a frame to its session

`Page.SessionFor(IFrame?)` is the single lookup. A frame that owns a session is routed to it; every other frame, including a same-process child of an out-of-process frame, falls through to the page's own session. That fallback is what keeps every existing round trip byte-identical.

Because adoption is driven by an event, a caller can hold a frame before its session has finished initializing. The initialization task is recorded while it runs and awaited by anything that reaches the frame, so a locator against a frame that has just appeared waits rather than failing for being early.

One measurement does not follow this pattern automatically. A renderer reports box-model quads against its own local root, so for a frame in its own process the coordinates are frame-local and know nothing about where the frame was embedded. `DOM.getFrameOwner` on the parent's session gives the hosting element, whose content-box origin is the offset, accumulated across every process boundary up to the page. Input needs none of this: `Input.dispatchMouseEvent` stays on the page session in page coordinates and the browser routes hit-testing itself.

**`Target.detachedFromTarget` is not the same as a frame being removed.** A cross-origin frame that navigates back to its parent's origin gives up its target and keeps existing. Detach drops the session routing, the cached isolated world, and the execution-context entries, and leaves the frame in place. `Page.frameDetached` from the parent stays the only signal that a frame has actually gone away.

### Isolated worlds

`Page.createIsolatedWorld` creates a world that shares a frame's document but not its globals, on the session that owns the frame. The resulting execution context is cached per frame and dropped when the frame navigates, since the world belongs to that document. Callers select one through `EvaluateOptions.World`; the main world is the default.

---

## BiDi Transport

`BiDiTransport` mirrors `CdpTransport` structurally but differs in several protocol-level details.

### No Session ID in Commands

The CDP `sessionId` field in outbound command envelopes has no BiDi equivalent. `BiDiCommandEnvelope` carries only `id`, `method`, and `params`. Context scoping (the BiDi equivalent of CDP sessions) is expressed inside the params payload of each command, not as an envelope field.

### BiDiInboundDiscriminator

CDP uses the presence or absence of the `id` field to distinguish responses from events. BiDi uses an explicit `type` field with three values: `"success"`, `"error"`, and `"event"`. The `BiDiInboundDiscriminator` record captures all envelope fields and the receive loop inspects `type` to route the message:

- `"success"` or `"error"` with a non-null `id`: the message is a command response and is dispatched to the matching pending TCS.
- `"event"` with a non-null `method`: the message is an event and is dispatched to event channels.

Error responses carry `error` (a short error code string) and `message` (a human-readable description) rather than CDP's numeric `code` field.

The protocol log hooks into `BiDiTransport` at the same two places as `CdpTransport`. With no session in the envelope, BiDi lines always show `-` for the session, and the browsing context stays inside the params. An error response is logged with its error code string and message.

### Context-Based Event Routing

Where CDP scopes events to a session ID, BiDi scopes events to a browsing context ID carried inside the event params as the `"context"` property. `BiDiTransport.DispatchEvent` extracts this field when present and builds a channel key of `"biDiEventName|contextId"`.

Additionally, `DispatchEvent` routes every context-specific event to a second wildcard channel keyed as `"biDiEventName|"` (empty context ID). This allows browser-level subscribers to receive events from any context without knowing the context ID in advance.

Channel cleanup uses `RemoveChannelsForContext` rather than `RemoveChannelsForSession`, but the mechanics are identical: all keys with a matching suffix are removed and their writers are completed.

### CreateSessionAsync

BiDi requires an explicit `session.new` handshake after the WebSocket connects. `BiDiTransport.CreateSessionAsync` sends this command, parses the returned `sessionId`, and returns it to the caller. This must be called before sending any other BiDi commands. The CDP transport has no equivalent step; the CDP protocol is ready immediately after the WebSocket connects.

### BiDiSession and Translation

`BiDiSession` implements `IMotusSession` using a translation registry. Rather than calling BiDi natively for each CDP method, `BiDiSession.TranslateAndSendAsync` looks up the CDP method name in `BiDiTranslationRegistry` to obtain a translation object that rewrites the params, sends the BiDi command via `BiDiTransport.SendRawAsync`, and rewrites the result back into the CDP response shape. This allows the engine layer to issue CDP-shaped calls uniformly without branching on transport type.

Event subscriptions in `BiDiSession` also pass through `BiDiEventMap.GetEventTranslation` to remap CDP event names to BiDi event names and translate event payloads. Before yielding the first event for a given BiDi event name, `BiDiSession.EnsureSubscribedAsync` sends a `session.subscribe` command with the event name and, where applicable, the context ID. This subscription is tracked per-session in a `HashSet<string>` so it is only sent once.

Script commands need more than a renamed method too, because CDP and BiDi name remote objects and carry values differently. The engine keeps a single opaque `objectId` string per remote object, while BiDi names a DOM node by its `sharedId` and any other object by a realm-bound `handle`. `BiDiScriptValues` hands a node out as its shared id with a `sharedId:` prefix and anything else as its handle, and turns the id back into `{ "sharedId": ... }` or `{ "handle": ... }` wherever it is sent as `this` or as an argument. A shared id is the same every time a node is serialized, so an element that two queries find is the same id both times, and it is the reference `input.setFiles` takes, which is how `DOM.setFileInputFiles` translates. Values travel as BiDi typed values both ways: a CDP argument becomes a local value, an object as a list of key and value pairs, and every argument is passed on, an empty one as `undefined`, so later ones keep their positions. A result comes back with its contents rebuilt as the JSON `JSON.stringify` would give, which is what a CDP call made by value returns, with a number JSON cannot hold reported as an `unserializableValue`.

BiDi has no command that lists an object's properties, so `Runtime.getProperties` becomes a `script.callFunction` that returns the object to itself, serialized one level deep, and each element or entry becomes a property. That is what the selector strategies read: they evaluate their query to an array of elements and then make an element handle from each entry, so every strategy that queries the page, and every chained query, works on Firefox through this one translation. Only nodes and primitives among the entries come back usable, since BiDi gives a handle only to the value a call returns.

Key events need more than a renamed method. CDP names a key by its DOM `key` value, such as `"Enter"` or `"Shift"`, but a WebDriver key action takes a single character, and every key that produces no character is named by the Private Use Area code point the WebDriver key table gives it: U+E006 for Enter, U+E004 for Tab, U+E008 for the left Shift and U+E050 for the right one. `BiDiKeyValues` does this mapping, and it reads the CDP `code` as well, so the right-hand modifiers, the numpad Enter and the numpad digits keep their location. A key that produces a character is sent as that character, and a key WebDriver has no value for, such as CapsLock, fails with a `NotSupportedException` before anything is sent. The CDP `modifiers` bitmask is not carried over, because WebDriver keeps the keys an input source holds between commands and derives the modifiers from them. A CDP `char` event becomes a pause, because a WebDriver key down already produces the key's text.

---

## Source-Generated Protocol Bindings

The `Motus.Codegen` project is a Roslyn incremental source generator that reads the two CDP protocol JSON files distributed with Chrome (`browser_protocol.json` and `js_protocol.json`) and emits typed C# records for every domain.

### CdpGenerator

`CdpGenerator` is the entry point, implementing `IIncrementalGenerator`. It registers two `AdditionalTextsProvider` pipelines that select each protocol file by filename. The two pipelines are combined with `Combine` and fed into a single `RegisterSourceOutput` callback. Parsing is deferred into the output callback (rather than into a `Select` transform) to avoid equality comparison issues with `ImmutableArray` in the incremental pipeline. For each domain, the generator calls `DomainEmitter.Emit` and adds the result as a source file named `Motus.Protocol.{DomainName}Domain.g.cs`.

### CdpSchemaParser

`CdpSchemaParser.Parse` reads a protocol JSON string using `System.Text.Json.JsonDocument` and returns an `ImmutableArray<CdpDomain>`. The parser walks the `domains` array and for each domain extracts:

- **Types**: classified into `StringEnum` (string type with an `enum` array), `Object` (object type with `properties`), `ArrayType` (array type), or `Alias` (scalar alias). String enums additionally capture the list of allowed string values.
- **Commands**: each command captures `parameters` and `returns` property arrays.
- **Events**: each event captures a `parameters` property array.

All items carry `deprecated` and `experimental` boolean flags read from the JSON.

Properties include `$ref` (cross-domain type references use `Domain.TypeId` notation), `type`, `optional`, `items.$ref`, `items.type`, and inline `enum` values.

### DomainEmitter

`DomainEmitter.Emit` produces a complete C# source file for a single domain. The generated file contains one `public static partial class {DomainName}Domain` and within it:

- **Enums**: one `public enum` per `StringEnum` type, decorated with `[JsonConverter(typeof(JsonStringEnumConverter<T>))]`. Each member carries `[JsonStringEnumMemberName("...")]` with the original camelCase protocol string.
- **Object records**: one `public sealed record` per `Object` type, with constructor parameters that mirror the CDP properties. Required parameters are emitted before optional ones. Each parameter carries `[property: JsonPropertyName("...")]` when the CDP property name differs from the PascalCase C# parameter name.
- **Command params and response records**: for each command, a `{CommandName}Params` record and a `{CommandName}Response` record. Empty parameter or return lists produce a no-argument record.
- **Event records**: one `{EventName}Event` record per event, following the same parameter conventions.

Deprecated and experimental items receive `[System.Obsolete]` annotations.

### TypeResolver

`TypeResolver` maps CDP type references to C# type strings in two passes. Pass one registers all non-array types. Pass two registers array alias types, which may reference types from pass one. At usage sites, `Resolve(CdpProperty, currentDomain)` returns the C# type string including a trailing `?` for optional properties.

Primitive mappings: `string` to `string`, `integer` to `long`, `number` to `double`, `boolean` to `bool`, `object` and `any` to `System.Text.Json.JsonElement`. Unknown `$ref` values fall back to `System.Text.Json.JsonElement`.

---

## Capability Flags

`MotusCapabilities` is a `[Flags]` enum that expresses what a given transport natively supports. `CdpTransport.Capabilities` returns `MotusCapabilities.AllCdp`; `BiDiTransport.Capabilities` returns `MotusCapabilities.AllBiDi`.

| Flag | Value | Transport |
|---|---|---|
| `TargetMultiplexing` | `1 << 0` | CDP |
| `FetchInterception` | `1 << 1` | CDP |
| `EmulationOverrides` | `1 << 2` | CDP |
| `Tracing` | `1 << 3` | CDP |
| `BiDiNetworkIntercept` | `1 << 4` | BiDi |
| `BiDiScriptEvaluation` | `1 << 5` | BiDi |
| `BiDiInputActions` | `1 << 6` | BiDi |
| `SecurityOverrides` | `1 << 7` | CDP |
| `AccessibilityTree` | `1 << 8` | CDP |
| `PerformanceMetrics` | `1 << 9` | CDP |
| `CodeCoverage` | `1 << 10` | CDP |
| `AllCdp` | composite | CDP |
| `AllBiDi` | composite | BiDi |

`AllCdp` combines `TargetMultiplexing`, `FetchInterception`, `EmulationOverrides`, `Tracing`, `SecurityOverrides`, `AccessibilityTree`, `PerformanceMetrics`, and `CodeCoverage`. `AllBiDi` combines `BiDiNetworkIntercept`, `BiDiScriptEvaluation`, and `BiDiInputActions`.

Feature code that requires a specific capability calls `CapabilityGuard.Require(session.Capabilities, requiredFlag, featureName)`. If the flag is absent, `NotSupportedException` is thrown with a message that names both the feature and the active transport (for example, `"'Tracing' is not supported by the current browser transport (Firefox/WebDriver BiDi)."`).

`CapabilityGuard.GetTransportDescription` provides the human-readable transport name used in that message. It matches on `CdpTransport` to return `"Chrome/CDP"` and on `BiDiTransport` to return `"Firefox/WebDriver BiDi"`, with a fallback to the runtime type name for any future transports.

---

## NativeAOT Serialization

All JSON serialization in Motus uses `System.Text.Json` source generators rather than reflection. `CdpJsonContext` and `BiDiJsonContext` are `JsonSerializerContext` subclasses annotated with `[JsonSerializable]` attributes for every envelope type and every hand-written protocol record the engine uses. All `SendAsync` and `SubscribeAsync` overloads on `CdpSession` and `BiDiSession` accept `JsonTypeInfo<T>` parameters that callers must supply from `CdpJsonContext.Default` (or `BiDiJsonContext.Default`).

This design has two consequences:

- There is no reflection at serialization time, which is required for NativeAOT publishing and reduces startup cost.
- Adding a new command or event type to the engine layer means writing its record and adding a corresponding `[JsonSerializable]` entry to the context by hand. The records `Motus.Codegen` generates are not registered in either context, and the engine does not use them.

---

## See Also

- [Plugin Interfaces](../extensions/plugin-interfaces.md) - extensibility hooks and registration
- [Architecture Overview](overview.md) - project structure and data flow
- [Browser Lifecycle](browser-lifecycle.md) - launch, connection, and disposal
- [Frames and iframes](../guides/frames-and-iframes.md) - the frame model this session routing sits under
