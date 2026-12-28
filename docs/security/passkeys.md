# Passkeys

Apply the `AddAccountPasskeys` migration with the normal database migrator before deploying the API. Configure `OpenIddict__Issuer` or `Passkeys__Origin` with the public HTTPS origin, including any nonstandard port. Behind a proxy, preserve the public host and configure trusted forwarding for HTTPS. The host becomes the WebAuthn relying party ID. Changing it can prevent existing passkeys from working.

Use a browser supporting WebAuthn JSON conversion and a device supporting discoverable credentials with user verification. Local authentication must be the default. The account must be active, have local credentials and be outside the designated emergency administrator account.

1. Open `/Account/Passkeys` or choose **Manage passkeys** on the sign-in page. Sign in if prompted.
2. Confirm your password and any enrolled authenticator, or sign in again with a user-verified passkey within five minutes. Choose **Add a passkey**. Complete your device's prompt.
3. In a separate private window, choose **Sign in with a passkey** and verify your identity on the device.
4. To revoke a credential, expand its entry, confirm as above and choose **Remove this passkey**. Remove the saved copy from your password manager separately.

The server stores the public credential and its authentication counter. Challenges expire after three minutes and are consumed once. Credentials are bound to the account security version. Administrative password resets retire existing enrollment. [My Account](my-account.md) password changes, mailbox recovery and email changes carry active passkeys forward while ending sessions. A passkey baseline requires [invited users](my-account.md#complete-an-invitation) to verify a new passkey before activation. Retired keys stay inactive. You can remove inactive entries from the same page. Removing a passkey does not terminate existing sessions. Use session revocation when needed.

## Remove the password

Apply the [native authentication migration](local-authentication.md) first. Register at least two passkeys with independently accessible backups. For older registrations, sign in once with each to record the current relying party. Check each passkey before continuing.

Sign in with a passkey, open **Manage passkeys** and choose **Remove password and use passkeys only** within five minutes. The change signs out existing sessions, retires the password, TOTP and recovery codes, and preserves active passkeys. A password reset cannot restore the password. Sign in with a retained passkey to add a new one without a password prompt. Always add a replacement before removing a backup. Losing all copies can permanently lock out the account.

For ordinary administrative use see [explicit local administrator opt-in](local-authentication.md#local-administrator-rehearsal).
