# Proposal: minimal scoped headless enrollment

**Design for review, not an implemented or approved wire contract.** Requested by
the owner after the [implemented-contract audit](headless-client.md), under #388.
This does not authorize enrollment, release, migration or connecting HA. After
review by an independent security-review agent using Anthropic Claude Opus 5.5,
the owner approved only the bounded host-only foundation described below:
opt-in, off by default, and disposable-host testing.
The review found an existing unpinned-peer authority gap and enrollment/standing-access
specification gaps; its completion is not implementation approval. The bounded
runtime foundation is tracked separately in [#402](https://github.com/danswett/agent-bridge/issues/402)
and [PR #407](https://github.com/danswett/agent-bridge/pull/407),
not merged or deployed by this documentation change.

## Scope and trust boundary

The first grant is an independently revocable **read-only service identity**,
approved at one host by its local owner. It does not depend on implementing the
entire signed fleet-roster UI/synchronization roadmap first. It does require a
generic host-side trusted-peer/grant boundary; a device-kind addition is not enough.
No HA dependency, custom cryptography, browser-held Bridge secret, service account
sign-in, person-device impersonation or new host action is included.

Assume the service can be compromised, the relay can misroute frames or lie about
presence/kinds, and requests, names and caller labels are untrusted. Existing local-owner/OS credential protection remains a trust boundary. A stolen
account token must not authorize an unpinned key on an enforcing host. A compromised
local OS user remains outside this boundary; the service receives neither the
owner's credentials nor an account-wide token.

**Prerequisite that cannot be hidden:** a host currently accepts remote Noise peers
without an owner-approved key/grant lookup. On every enforcing host,
unknown remote keys must be denied even when their encrypted intro says `app` or
`pwa`. Existing human peers require explicit owner-approved pins too. Otherwise a
malicious relay or relabelled new key could bypass a service-only dispatch check.
Do not seed those pins from unsigned presence, automatically trust the first
connection, or turn a pinned service key into a person key based on its intro.

This is a local trusted-peer store, not a claim that the full signed roster exists.
Mixed fleets are a release gate: older/unpinned hosts retain the audited baseline
trust gap. Before production enrollment, protocol/security owners must verify all
account-reachable hosts enforce the trusted-peer boundary, or approve an isolation
boundary that protects unsupported hosts independently of relay honesty. This
includes every relay sharing an account-token signing key: current deployment,
rolling-deploy overlap, rollback builds and the retained older deployment.
Within the same account there is no relay-independent isolation for an unupgraded
host: every reachable host must have enforcement enabled, not merely installed.
Verify that state over an authenticated channel to its pinned host key, not relay
presence or an unverified capability claim. Hiding an
old host in the HA UI or filtering only at the relay does not satisfy this gate.

## Proposed enrollment sequence

1. The HA backend generates its own existing-suite P-256 static key. It presents a
   versioned, bounded public request: request ID, key, fingerprint and desired
   target host. It receives **no** GitHub/account relay token. The frontend may show
   public enrollment data, never the private key or long-lived relay credential.
2. The owner transfers the full request/key at the target host through an
   owner-controlled authenticated channel, initially full-key paste or QR in both
   directions, never relay-supplied presence or a pending-device name. Person pins
   require the same authenticated transfer; they are not imported from the roster.
   The initial flow does not use a short matching fingerprint: the current
   eight-hex-character log prefix is not an approval code. Any later hash comparison
   needs at least 128 bits or a separately reviewed transcript-bound commit/reveal
   pairing protocol. Approval uses a new local
   management operation, subject to #67 and existing OS ACLs. The confirmation says
   this grants session/activity reads, including potentially sensitive content, but
   no answers, replies, launch, stop, update, trust, pairing or delegation.
   Names are display text only. Owner approval pins the full public key; the
   existing truncated routing ID alone is not the trust record.
3. Before approval the host is in the reviewed trusted-peer mode above. It durably
   records an explicit service-role grant and asks the relay to issue a **distinct,
   key-bound scoped credential**, using the host's existing authenticated
   connection. The relay verifies that the approving connection owns the named
   host and account; request fields cannot choose another account/approver.
   Grant issuance and retries bind the same request ID, key, scope and host,
   never implicitly expand permissions or enroll twice after a lost reply.
4. The backend proves possession through the existing challenge/proof machinery
   before claiming its credential over TLS. The exact claim/admission exchange,
   replay binding and expiry are reviewed before implementation; it must not
   introduce a second ad-hoc signing/key-agreement scheme. The backend also pins
   the host's full public key from the independently transferred owner-controlled
   public approval bundle,
   **not** from an unverified relay claim response.
5. Credential issuance, host durable grant and backend receipt are separate
   outcomes. Pending/failed/expired approval is not connected success. Canceled
   or uncertain enrollment remains non-actionable and can be inspected/revoked
   locally; reconciling an identical request cannot upgrade it.
6. On connection the relay validates credential purpose, account, subject key,
   permitted host, expiry and revocation, then the existing key-possession proof.
   A scoped credential cannot select `app`/`pwa`/`host`, authorize a different key,
   authenticate an account-management endpoint or mint another credential.
   The same key claiming a different kind still has the stored service role.
7. Noise and its existing prologue/peer verification remain unchanged. After
   authenticating the remote static key, the host constructs authorization context
   from its own trusted-peer store, independent of relay claims and `PeerKind`.
   The client verifies its approved host pin and negotiated scoped-read version;
   older hosts fail as unsupported, with no person-device fallback.

An authenticated host connection is not itself proof of a new local owner approval.
The host-side enrollment operation must be reachable only through its guarded local
management path, never a service request or an automatic relay challenge callback.
Account sign-in remains rendezvous admission, not authorization at an enforcing
host. This deliberately changes the baseline authority of previously unpinned
account-token devices; existing person peers must be explicitly pinned before
enabling the mode.

## Owner-approved host-only foundation

The first runtime slice is opt-in and off by default. It preserves legacy behavior
when disabled; that baseline remains unsuitable for scoped enrollment. It changes
no relay credential or enrollment flow and is tested only on disposable hosts.

| Pinned role | Remote authority in enforcing mode |
|---|---|
| Person | Existing registered person operations except `session.transfer`, subject to all existing checks |
| Host | `hello`, `usage.get` (including shared readings), `session.transfer` only; no `usage.subscribe` |
| Service | `hello`, `sessions.list`, `session.get`, `sessions.subscribe` only |
| Unknown/unpinned | None, regardless of claimed intro kind |

Use the full Noise-authenticated `PeerStatic` key, never the truncated routing ID,
display name or `PeerKind`. Authorize at the common remote handler on **every**
request, including channels the host initiated; an admission check only in the
responder path is insufficient. Reject unpinned peers in the shared intro path
for both handshake directions. Outbound usage/transfer peers must have host-role
pins, not merely relay presence labelled `host`.
Host pins require the same owner-controlled full-key transfer as person/service
pins; a relay-provided key or short fingerprint is not approval.

Principals inside requests do not inherit the carrier's authority. Resolve transfer
signers/`Principal.Device` and `By`, destination/source devices (`To`/`From`) and
folder-trust people against this host's appropriate role pins. A person pinned only
at host B cannot obtain host A's sessions through a trusted host B. Keep existing
MAC, folder-trust, stale-request and read-only checks as additional requirements.
Unknown operations are denied, not inherited by a new capability or intro kind.

The versioned local store binds the full SEC1 key, role, host/account, generation,
expiry and revocation. Writes are atomic and durable using the existing durable
file mechanism. Missing, truncated, corrupt or newer-schema state fails closed
while enforcement is enabled. The enforcement switch lives outside that store,
so deleting the store cannot disable enforcement. Re-approval creates a new
generation; revoked or observably expired generations stay invalid after reload. Active expiry uses a
monotonic deadline so moving the wall clock back cannot prolong an open grant.
Detected clock rollback fails closed rather than renewing authority. The pilot
treats any observed backward UTC movement, including a clock correction, as a
lockout until explicit owner reset; this is not a production clock-tolerance policy.

Enforcement takes effect only at a host restart, not by live-editing the mode.
Every open channel is nevertheless rechecked on pin changes and expiry, including
outbound event sends and already-running feeds. Existing `PeerUsage` readings from
devices without current host-role pins are discarded when enforcing.

Standing access is authority too: saved Web Push subscriptions must bind the full
approved person key, store epoch and grant generation, not just a relay device ID. Legacy,
unbound subscriptions are dropped in enforcing mode and require an authorized
person to register again. Recheck that binding at enqueue and delivery time;
revocation, expiry, reset or reload removes unauthorized subscriptions and queued
notices, as well as closing channels and feeds. A later reapproval must not
reactivate an earlier subscription generation. Notices already handed to the push
sender cannot be recalled, including in-flight sends. Cover legacy-to-enforcing restart, revocation/expiry with queued notices,
reload and active feeds in tests.

Initial pin management is explicit seeding through the existing guarded app-only
`host.peers.*` management boundary, not a remote operation, enrollment UI or automatic
presence import. The #67 caller guard is a safety rail, **not** a boundary against
arbitrary processes running as the same OS user, which can read/change that user's
files. OS user-presence confirmation remains a separate enrollment decision.

Whole-machine or store rollback cannot be detected from the rolled-back local
files alone. This slice does not promise that property. Restoration requires an
owner-controlled trust reset and reapproval; production service enrollment also
requires an independently fresh relay revocation anchor and a tested recovery
procedure. Backups must not automatically reactivate old grants. HA key storage,
backup protection and restore/re-enrollment are separate unapproved lifecycle work.

## Grant and enforcement

The persisted host record binds schema version, full subject key, account/host
binding, service principal, exact operation allowlist, grant ID/generation,
expiry and revocation state. Normal new keys are denied until explicitly approved.
Role changes, a new target host or broader scope require a new owner confirmation.
Use protected local storage with atomic replacement and explicit corruption errors.
Do not resurrect a revoked generation from a stale relay reply or reinstall:
missing/corrupt trust state fails closed. Backup restoration requires a documented
owner-controlled trust reset/re-enrollment, not automatic old-grant activation.

Initial operation allowlist:

| Allowed | Denied |
|---|---|
| `hello`, `sessions.list`, `session.get`, `sessions.subscribe` | Every other operation, including unknown future operations |

Authorization follows the bidirectional/nested-principal rules above and precedes
**every** remote dispatch entry point, not just
`SessionService.HandleAsync`; hello advertises the intersection of host capability
and grant. Subscriptions belong to the grant and cannot outlive revocation/expiry.
No usage, attachment/blob, push, roster-forget, update, launch/options, folder-trust,
transfer or pairing operation is implicitly a read grant. Service relay control
operations are also default-deny; presence is limited to approved target hosts.

Do not reuse `Tokens.Validate`'s current account-only result for scoped credentials.
The issuer/validator must return a distinct authenticated principal/purpose with
mandatory audience, subject-key, scope, expiry and revocation checks. Omission of
any required field fails closed; existing account-token endpoints must reject the
new purpose. Purpose fields alone are insufficient: the audited-base validator
ignores unknown claims in a token signed with its account-token key. Scoped
credentials must use a separate signing-key domain and structurally distinct
encoding so that **unmodified older account-token validators reject them**.
Reuse the project's reviewed key-derivation/library patterns, not new cryptography;
the exact derivation/encoding remains a separate protocol decision. Test rejection
with the audited-base validator, not only a patched current validator. The current
account validator must also explicitly reject scoped purposes.

Before any production enrollment, the owner must decommission or re-key every
older deployment sharing the account-token signing key and verify rollback cannot
restore an incompatible validator. This document authorizes neither operation.
The claim proof requires a separate purpose label binding request ID, key, account,
host and purpose, with specified replay/retry/lost-reply behavior; the existing
admission proof alone is not a claim protocol. Exact token/library and control
schemas remain review items, not an implemented wire contract.

Reads are attributed to `service@<device-id>` (proposed label), not an HA person or
an agent session. They never alter `Session.Driver`. HA user/automation labels
cannot assert Bridge authority; future controls need a separate approved
delegation/attribution design and remain outside this grant.

## Expiry, revocation and failures

Candidate review budgets are access credentials lasting at most 15 minutes,
grant-expiry enforcement at the host, and relay revocation propagation within
60 seconds across every serving deployment/replica, including rolling/rollback
overlaps. The current deployment has one replica; this is not evidence that multiple
replicas or durable shared revocation already exist. Renewal proves the same key and cannot extend the
owner-approved grant expiry or widen its scope. The service never obtains an
account token or a general refresh credential.

Local revocation durably advances the grant generation and immediately closes
all associated host channels/subscriptions and fails pending reads. Relay
revocation stops admission/renewal and existing service routes on every serving
deployment. Socket admission is not enough: expiry is enforced on existing sockets,
and scope is enforced on every frame in both routing directions;
a failed freshness check becomes denial, not indefinite cached permission.
An owner must be able to revoke at the host even when the relay is unavailable.
Clock rollback, stale cache, restore and interrupted persistence need tests.

The host pin and grant, not the relay revocation timer, protect session data from
an untrusted relay. Credential renewal is admission renewal, not grant approval.
Network reconnect needs backoff, fresh authorization and an authoritative snapshot.
No failed/unknown outcome becomes an empty successful fleet or an automatic retry
that changes authorization. Pending requests, credentials, proofs and names are
bounded/rate-limited; logs never include credentials, full requests or session text.

## Review gates and implementation slices

The independent design review and owner's explicit role/store/rollout decision
permit only the host-only foundation above, subject to independent review of its
actual implementation. Before any relay credential, claim, enrollment or HA runtime
slice, protocol/security owners must still settle authenticated full-key transfer,
proof binding, credential encoding/key separation, every-serving-deployment
revocation/rollback, lifetime budgets, HA key storage and local user-presence needs.
Select maintained libraries before crypto implementation. This design is not
proof of runtime enforcement or a finished pairing protocol.

1. Implement/test the owner-approved host-only foundation, protected store,
   bidirectional/nested-principal default-deny dispatch and revocation-owned
   subscriptions on disposable hosts. Exercise the
   key under every claimed kind and through every dispatch/control path; approved
   human peers retain their explicitly granted existing behavior.
2. After the remaining decisions, implement/test isolated staging relay credential
   admission/claim/renewal/revocation, then guarded local enrollment. Test legacy
   validator rejection, live-socket expiry, per-frame scope, subject/account/host/
   purpose substitution, replay, expired/revoked generations and lost replies.
3. Prove Python/.NET encrypted interoperability, pinned host identity, lifecycle,
   limits and snapshot recovery, including malicious relay metadata, wrong peers,
   unsupported hosts and mixed-fleet fail-closed behavior.
4. Enable only read-only HA lifecycle/entities after independent authorization/
   crypto review, exact-head Copilot review and required CI. HA controls, HACS
   release, migration and compatibility-connector retirement remain later gates.

No live HA, legacy state or production relay deployment is authorized. G5/G6/G7,
owner-only management and existing protocol/workstream ownership remain intact.
