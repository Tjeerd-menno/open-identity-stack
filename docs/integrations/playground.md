# OIDC Playground

Use **Applications → OIDC Playground** in Management Web or visit `/playground` on the issuer. The playground uses a real authorization code flow with PKCE and an isolated result cookie. It uses the browser's normal sign-in session. Consent decisions may persist.

## Set up the public client

1. Set `OpenIddict__Issuer` to the public HTTPS issuer. The API must be able to reach its discovery, signing key and token endpoints using a trusted certificate.
2. Register a dedicated single-page application with client ID `ois-playground`, or set `Playground__ClientId` to match a different dedicated public client.
3. Enable authorization code with PKCE and copy the exact redirect URI shown on the page, for example `https://identity.example.org/playground/callback`. Use no client secret.
4. Allow `openid` and the optional scopes you plan to exercise. Choose from `profile`, `email` and `roles`. The playground does not request administrative, API or offline access.

## Run a flow

Choose scopes and optionally **Require a new sign-in**. Run the flow and complete any sign-in and consent prompts. Review the requested and granted scopes, token type, lifetime and selected validated ID token claims. The page consumes the result cookie on first display. **Clear result** clears the display and keeps your normal session.

If the authorization server rejects the redirect, compare the scheme, host, port and path against the registered URI. If discovery fails, verify that the API can reach its own issuer. The playground does not register clients automatically or display raw tokens.
