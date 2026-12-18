# Passkeys

Apply the `AddAccountPasskeys` migration with the normal database migrator before deploying the API. Configure `OpenIddict__Issuer` or `Passkeys__Origin` with the public HTTPS origin, including any nonstandard port. Behind a proxy, preserve the public host and configure trusted forwarding for HTTPS. The host becomes the WebAuthn relying party ID. Changing it can prevent existing passkeys from working.

Use a browser supporting WebAuthn JSON conversion and a device supporting discoverable credentials with user verification. Local authentication must be the default. The account must be active, have a password and be outside the designated emergency administrator account.

1. Open `/Account/Passkeys` or choose **Manage passkeys** on the sign-in page. Sign in if prompted.
2. Confirm your password and choose **Add a passkey**. Complete your device's prompt.
3. In a separate private window, choose **Sign in with a passkey** and verify your identity on the device.
4. To revoke a credential, expand its entry, confirm your password and choose **Remove this passkey**. Remove the saved copy from your password manager separately.

The server stores the public credential and its authentication counter. Challenges expire after three minutes and are consumed once. Credentials are bound to the account security version. A version change, including a password reset, requires fresh enrollment. You can remove inactive entries from the same page. Removing a passkey does not terminate existing sessions. Use session revocation when needed.

Passkey sign-in creates a normal local session. Existing administrative MFA requirements, freshness checks and approval workflows still apply.
