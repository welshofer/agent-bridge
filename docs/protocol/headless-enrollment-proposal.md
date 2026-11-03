# Proposal: minimal scoped headless enrollment

**Design for review, not an implemented or approved wire contract.** Requested by
the owner after the [implemented-contract audit](headless-client.md), under #388.
This does not authorize runtime changes, release, migration or connecting HA.

## Scope and trust boundary

The first grant is an independently revocable **read-only service identity**,
approved at one host by its local owner. It does not depend on implementing the
entire signed fleet-roster UI/synchronization roadmap first. It does require a
generic host-side trusted-peer/grant boundary; a device-kind addition is not enough.
No HA dependency, custom cryptography, browser-held Bridge secret, service account
sign-in, person-device impersonation or new host action is included.

Assume the service can be compromised, the relay can misroute frames or lie about
presence/kinds, and requests, names and caller labels are untrusted. Existing
local-owner/OS credential protection remains a trust boundary. A compromised local
owner or stolen person account token is outside this new service grant's authority;
the proposal must not give either credential to the service.

**Prerequisite that cannot be hidden:** a host currently accepts remote Noise peers
without an owner-approved key/grant lookup. On a host accepting scoped clients,
unknown remote keys must be denied even when their encrypted intro says `app` or
`pwa`. Existing human peers require explicit owner-approved pins too. Otherwise a
malicious relay or relabelled new key could bypass a service-only dispatch check.
Do not seed those pins from unsigned presence, automatically trust the first
connection, or turn a pinned service key into a person key based on its intro.

This is a local trusted-peer store, not a claim that the full signed roster exists.
Mixed fleets are a release gate: older/unpinned hosts retain the audited baseline
trust gap. Before production enrollment, protocol/security owners must verify all
account-reachable hosts enforce the trusted-peer boundary, or approve an isolation
boundary that protects unsupported hosts independently of relay honesty. Hiding an
old host in the HA UI or filtering only at the relay does not satisfy this gate.

## Proposed enrollment sequence

1. The HA backend generates its own existing-suite P-256 static key. It presents a
   versioned, bounded public request: request ID, key, fingerprint and desired
   target host. It receives **no** GitHub/account relay token. The frontend may show
   public enrollment data, never the private key or long-lived relay credential.
2. The owner transfers/checks that request at the target host through a new local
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
   the host's full public key from an owner-confirmed public approval bundle,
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
Existing account-token holders already carry the broader baseline authority; this
proposal does not pretend to redesign that existing account enrollment model.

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

Authorization must precede **every** remote dispatch entry point, not just
`SessionService.HandleAsync`; hello advertises the intersection of host capability
and grant. Subscriptions belong to the grant and cannot outlive revocation/expiry.
No usage, attachment/blob, push, roster-forget, update, launch/options, folder-trust,
transfer or pairing operation is implicitly a read grant. Service relay control
operations are also default-deny; presence is limited to approved target hosts.

Do not reuse `Tokens.Validate`'s current account-only result for scoped credentials.
The issuer/validator must return a distinct authenticated principal/purpose with
mandatory audience, subject-key, scope, expiry and revocation checks. Omission of
any required field fails closed; existing account-token endpoints must reject the
new purpose. Exact token encoding/library and control-message schemas are review
items, not established by this document.

Reads are attributed to `service@<device-id>` (proposed label), not an HA person or
an agent session. They never alter `Session.Driver`. HA user/automation labels
cannot assert Bridge authority; future controls need a separate approved
delegation/attribution design and remain outside this grant.

## Expiry, revocation and failures

Candidate review budgets are access credentials lasting at most 15 minutes,
grant-expiry enforcement at the host, and relay revocation propagation within
60 seconds across replicas. Renewal proves the same key and cannot extend the
owner-approved grant expiry or widen its scope. The service never obtains an
account token or a general refresh credential.

Local revocation durably advances the grant generation and immediately closes
all associated host channels/subscriptions and fails pending reads. Relay
revocation stops admission/renewal and existing service routes on every replica;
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

Before any runtime PR, protocol/security owners review the trusted-peer rollout and
mixed-fleet gate, local approval/claim binding, typed credential purpose and
renewal/revocation persistence. They also settle the candidate lifetime budgets and
wire schemas, and select maintained implementation libraries. This design must not
be treated as independent security approval or a finished pairing protocol.

1. Implement/test generic trusted-peer context, protected store, default-deny
   dispatch and revocation-owned subscriptions on disposable hosts. Exercise the
   key under every claimed kind and through every dispatch/control path; approved
   human peers retain their explicitly granted existing behavior.
2. Implement/test guarded local enrollment and typed relay credential admission/
   claim/renewal with durable multi-replica revocation. Test subject/account/host/
   purpose substitution, replay, expired/revoked generations and lost replies.
3. Prove Python/.NET encrypted interoperability, pinned host identity, lifecycle,
   limits and snapshot recovery, including malicious relay metadata, wrong peers,
   unsupported hosts and mixed-fleet fail-closed behavior.
4. Enable only read-only HA lifecycle/entities after independent authorization/
   crypto review, exact-head Copilot review and required CI. HA controls, HACS
   release, migration and compatibility-connector retirement remain later gates.

No live HA, legacy state or production relay deployment is authorized. G5/G6/G7,
owner-only management and existing protocol/workstream ownership remain intact.
