# OpenID Connect Certification Scope

## Product

OpenIdentityStack

## Certification Type

OpenID Provider

## Initial Certification Profiles

- OpenID Connect Core Basic OP
- Discovery-based OP configuration
- Authorization Code Flow
- PKCE
- Static client registration

## Deferred Profiles

- Dynamic Client Registration
- Implicit Flow
- Hybrid Flow
- Logout profiles
- FAPI
- OpenID Federation
- eKYC / Identity Assurance
- Request Objects (JAR) — see below

## Request Objects (JAR)

Request objects are **not supported**. An authorization request carrying a `request`
parameter is rejected with `error=request_not_supported`.

**No protocol parameter inside the object is honoured as an authorization request.**
The signature is not verified, the object is not merged into the request, and
`redirect_uri`, `response_type`, `scope` and the rest are read from the query
string only. Two delivery values are the deliberate exception, and only so the
error can reach the channel the client is listening on: when the query string
omits them, the OP Base64URL-decodes the payload and reads **`state`** and
**`response_mode`**, and nothing else. That decode is unauthenticated
attacker-controlled input, so it is failure-tolerant by construction — a
malformed segment, invalid JSON, or a non-string value yields no value rather
than an error. `state` is only echoed back to an already-validated
`redirect_uri`. `response_mode` is honoured only when it is `query`, `fragment`,
or `form_post`; any other value leaves the error on the authorization endpoint
instead of downgrading it to a query redirect. An outer `response_mode` still
wins when the query string carries one.

How the error reaches the client therefore depends on the requested response mode
and the *outer* query string:

- **Outer `redirect_uri` present and registered for the client** — the error is
  delivered there with `error`, `error_description` and `state`, as OpenID Connect
  Core §3.1.2.6 prescribes. `response_mode=form_post`, including when that mode is
  carried only inside the rejected request object, is an auto-submitting HTML form
  (`text/html;charset=UTF-8`) rather than a redirect. The same encoding is used for
  every authorization error that can be returned to that client, not only
  `request_not_supported`.
- **Outer `redirect_uri` absent, present but not registered, or the client unknown** —
  no redirect is issued. The authorization endpoint keeps HTTP 400 and renders an
  HTML page (`text/html; charset=utf-8`) that says the request was rejected and shows
  the OAuth error code with a fixed server-side description. Raw request values are
  not copied onto the page. This is required, not a shortfall: §3.1.2.6 forbids
  redirecting to an unvalidated URI, and a `redirect_uri` carried only inside the
  request object is never processed, so it has not been validated.

Rejection is an explicitly permitted posture for the Basic OP profile.
`oidcc-unsigned-request-object-supported-correctly-or-rejected-as-unsupported` ends
`SKIPPED` once `request_not_supported` is delivered in the response mode the
request asked for. A query redirect when the object asked for `form_post` fails
the callback checks before that skip.
`oidcc-ensure-request-object-with-redirect-uri` sends an unregistered outer
`redirect_uri`, so it exercises the second case above. It is one of the modules that
pauses for an operator rather than reaching a machine verdict, and its `REVIEW`
ceiling is by design — see [`run-oidf-conformance-suite.md`](run-oidf-conformance-suite.md).

Discovery is therefore **deliberately silent** on
`request_object_signing_alg_values_supported`. Advertising a capability the OP does not
implement is a worse failure than advertising nothing: relying parties would build
against a signalled feature that never works, and discovery metadata is precisely what
the Config OP plan certifies. OpenIddict 7.6 provides no server-side request-object
support to enable, so implementing JAR would mean hand-writing the parse, signature
verification, `iss`/`aud` binding, algorithm-confusion and replay defences — work that
belongs with the deferred FAPI profile, not with Basic OP certification.

## Certification Environment

The certification environment is a dedicated public deployment of OpenIdentityStack used only for OpenID Foundation conformance testing.

The public issuer URL is intentionally environment-specific and is managed in private operational deployment assets outside this repository.

```text
https://<public-issuer-host>/
```

## Certification Claim

The project must not display the OpenID Certified mark until certification has been approved by the OpenID Foundation.

Until then, use this wording:

```text
OpenIdentityStack is designed to implement OpenID Connect using OpenIddict and is being prepared for OpenID Provider certification.
```
