# Generic headless client: implemented contract and prerequisites

Audit for #388, against commit `68972aca05123a5797d515195354a73b458bf110`.
Consumer: [HA client #2](https://github.com/danswett/agent-bridge-home-assistant/issues/2).
This records implementation evidence and missing prerequisites, not a completed
security audit or permission to enroll an unattended client.

## What exists

| Boundary | Implemented evidence | Limitation for a headless client |
|---|---|---|
| Account sign-in | `Transport/SignIn.cs`: device-code flow and account bearer token | Account sign-in is not approval of a scoped client identity |
| Relay admission | `Relay/RelayHub.cs`: validates bearer token, P-256 point and ephemeral ECDH/HMAC key-possession proof | Admitted kinds are `host`, `app`, `pwa`, `phone`, `test`; there is no headless kind or signed-roster approval/grant check in `AdmitAsync` |
| Identity and encryption | `Transport/Wire.cs`, `Noise.cs`, `ChannelHub.cs`: self-certifying key ID, Noise XX and addressed-peer key verification | An authenticated key is not proof of approved enrollment, least privilege or an automation's authority |
| Roster | `Transport/RelayClient.cs`: online presence and optional known/offline devices | This is account-scoped presence, not the signed trust/grants roster described in design section 5.4. `Known == null` means unavailable/unsupported, not an empty fleet |
| Application service | `Host/SessionService.cs`, wired by `Host/Program.cs` | Dispatch assumes admitted remote devices are the person's devices. It does not define a generic headless role or read-only grant boundary |
| Particular protected operations | `Transport/CommandMac.cs` and operation-specific person-kind checks | These are not evidence that every operation has the design's generic signed principal envelope |
| Read subscriptions | `Protocol/Sessions.cs`, `SessionService.cs`, `Transport/SecureChannel.cs` | A read-only client API does not prevent the same admitted identity from making other calls |

Paths in the table are relative to `src/AgentBridge.` (for example
`Transport/Wire.cs` means `src/AgentBridge.Transport/Wire.cs`).
The design's signed roster, matching-code approval, per-device revocation and
principal/grant model must not be presented as implemented by the admission path.
Adding a device kind alone does not establish those properties.

## Application conformance boundary

The HA repository's first slice is a read-only Python application layer over a
**supplied already-authenticated/decrypted channel**. It creates no connection or
identity, stores no key and implements no encryption. Its generated fixtures use
the C# `AgentBridge.Protocol` records and `ProtocolJson.Options` at the audited
commit. They prove serialization/application behavior, not real-host encrypted
transport, enrollment, revocation or end-to-end authorization.

The current Python slice supports `hello`, `session.get`, and `sessions.subscribe`;
it does not yet expose the protocol's `sessions.list`, which is included in the
proposed generic service allowlist. Protocol v1
has a 48 KiB UTF-8 message limit; `SecureChannel`'s larger plaintext allowance must
not replace that application budget. Requests use `id`, replies `re`/`ok`, and
events `ev`/`seq`/`data`. Unknown fields and enum strings must be tolerated.

Subscriptions start with a response, then snapshot upserts, then
`sessions.synced` with the response revision. The production source captures the
response count and that barrier under the same lock: one distinct upsert per
snapshot session before the barrier, with coalesced/live duplicate upserts only
after it. Only a consistent, complete barrier makes the replacement authoritative.
The current host feed can skip an oversized event without a sequence gap; a client
must not mistake a count mismatch for an empty successful fleet. Sequence numbers belong
to the whole channel. Unknown events consume sequence numbers too. A gap
invalidates the projection and requires a new subscribe; a new subscribe response
is the ordering barrier separating old-feed events from the replacement snapshot.
A new channel always needs a new subscription, never reuse of cached authority.
Discovery holds must remain distinguishable from an empty session set.

Requests, message bytes, event buffers and retained sessions need explicit bounds.
On exhaustion, disconnection or malformed messages, state becomes unavailable,
not an empty successful fleet. Pending calls fail. Timeout/cancellation must not
recycle a channel with ambiguous in-flight encryption/nonce state. Reconnect needs
bounded backoff and cancellation, and a fresh authenticated peer and snapshot.
Mutations must not be automatically replayed after lost acknowledgements.

Transport interoperability remains separate: the implemented suite is
`Noise_XX_P256_AESGCM_SHA256`, with SEC1 uncompressed P-256 points and Bridge's
existing relay/channel framing and prologue. Existing
`testdata/noise-xx-p256-vectors.json` and the .NET/browser tests are the baseline.
No maintained compatible Python SDK has been established by this slice; selecting
a library/adapter and independently reviewing interoperability is still required.
Do not implement custom crypto, borrow another device's keys or spoof an
`app`/`pwa` kind to get around admission.

## Required generic design and acceptance before production connectivity

Coordinate the following with current protocol/security owners under #388:

1. Define explicit owner-approved enrollment of a separately revocable headless
   identity, including reauthentication, credential storage, rotation and the
   existing-device approval path. Decide whether the signed-roster design is the
   supported implementation path rather than silently replacing it with sign-in.
2. Define and enforce host-side operation grants, beginning with read-only.
   Audit every dispatch entry point; omitted client buttons or advertised
   capabilities are not access control. Reject unsupported/older hosts instead
   of silently treating them as scoped.
3. Define human, agent and unattended automation attribution and delegation.
   HA authentication is not unrestricted Bridge person authority. Pairing,
   management/update, folder trust, allow-all launch and similar sensitive
   operations need explicit policy, not inherited person privileges.
4. Prove real transport behavior on disposable fixtures: wrong addressed peer,
   invalid proof, unapproved/revoked key, token expiry, forbidden operations,
   capability/version skew, restart, gaps, cancellation and lost acknowledgement.
   Include supported Python/.NET encrypted-channel conformance.
5. Obtain independent identity/authorization/crypto review, exact-head Copilot
   review, green required checks and zero unresolved threads before merging the
   corresponding runtime changes.

This audit makes no runtime authorization change and does not close #388 or HA
#2. HA lifecycle/entities follow the client prerequisite; controls stay disabled
until the above boundary is reviewed and enforced. Bridge #319 and G5/G6/G7 stay
intact. The built-in HA connector remains a compatibility path until verified
replacement and rollback; #389 does not authorize premature removal.

The owner selected **minimal scoped headless enrollment design first**, rather
than implementing the entire signed-roster roadmap immediately. See the
[review proposal](headless-enrollment-proposal.md), including the required
trusted-peer/mixed-fleet boundary. After independent review the owner approved only
the opt-in, default-off, disposable-host-only trusted-peer foundation. Credential,
enrollment and HA connectivity work still require the remaining protocol decisions
and independent review of actual runtime enforcement.
