# My Account

Open `/Account` on your issuer, for example `https://issuer.example.com/Account`. Sign in with your usual account. You do not need an administrator role or a Management Web entitlement.

## Change your details

1. Under **Profile**, edit your display name, language tag and time zone. For example, enter `nl-NL` and `Europe/Amsterdam`. Save and reload to check the result. If somebody updated the account first, reload before editing again.
2. Choose **Verify or change email**. Sign in again if the last human sign-in was over five minutes ago. Enter the address and send a verification link. The existing address remains effective.
3. Open the link in the browser signed in to the intended account. Check the pending address before confirming. The link expires in 15 minutes. A replacement invalidates the previous link. Wait at least one minute between requests.
4. Sign in again using the new address. The issuer sends a security notice to your previous verified address.

Provider-managed profiles and addresses are read-only. Ask the provider to change them. A link opened while signed out may lose the part following `#` during sign-in. Reopen the original email link after signing in. If JavaScript is unavailable, paste only the part after `#` into the code field. Treat it as a secret.

## Password and recovery

Use **Change password** to prove your current password and set a new one. Use **Forgot your password?** from the sign-in page when you no longer know it. Only verified active local password accounts outside emergency access can receive a recovery link. Every request shows the same response. Never forward a link to support.

Open the latest email and choose a different password within 15 minutes. Use 12 or more characters with uppercase and lowercase letters, a digit and a symbol. Opening the link alone makes no changes. The issuer signs you out on all devices after successful confirmation, invalidates outstanding reset links and queues a notice. Sign in from the beginning. Existing active passkeys, your authenticator and unused offline recovery codes remain in place. Pending challenges and temporary administrator-issued recovery codes expire when the password changes. Password recovery does not establish a session or satisfy an additional factor. See [local sign-in and recovery](local-authentication.md) to replace a lost authenticator.

After removing your password you can still edit your local profile, verify a new address and manage passkeys. Email recovery cannot restore your password. Sign in with a backup passkey.

If you see **Password change required**, enter your email, current password and a new password. No application session is created until setup finishes and you sign in again. For a lost factor or an inaccessible mailbox, contact your organization's support team for independent identity verification. See [Passkeys](passkeys.md).

## Review sessions, access and connections

- **Sessions and activity** lists the current browser and other active sessions, client IDs, timestamps and recent security events. Confirm before ending one session, all other sessions or every session. The issuer rejects credentials on their next authoritative check. A pending notification means a relying party has yet to acknowledge back-channel logout. Independently validating applications can retain access until their own credentials expire. See [credential termination](credential-termination-implementation.md).
- **Roles and application consent** separates direct assignments, inherited roles and temporary expiry from consent. Choose **Request or renew access** for a new review. A renewal stays pending until an administrator reviews it. Approval is possible after the previous grant expires. The requests page retains decisions.
- To withdraw consent, check the application and its scopes, select the confirmation box and choose **Withdraw consent**. This revokes your explicit grants and their dependent tokens for that application. Other applications and assigned roles remain available. A client requiring explicit consent must ask again.
- **Connected identities** shows only your own connections. Sign in again, enter the provider name supplied by your organization, authenticate there and check the issuer and subject before confirming. A matching email is never an association. You can cancel before confirmation. To disconnect, first sign in through an independent working method. Removing a connection withdraws its verification evidence and ends existing sessions. Provider-managed and quarantined associations cannot be removed here.

## Operator deployment and onboarding

1. Back up the database and Data Protection keys. Run the normal database migrator through `20261228184559_SelfServiceAccounts` before updating the issuer and Management Web. All replicas need synchronized clocks and the same protected Data Protection key ring. The migration adds profile revisions, a mandatory change flag, pending actions and protected outbox fields. Keep these records on rollback. An earlier issuer cannot enforce pending password changes or process account mail.
2. Set `OpenIddict__Issuer` to the canonical public HTTPS issuer. Configure and enable the existing email relay in Management Web and send a test message. Account links use the issuer, never request headers. Check **Mail history** for delivery state and relay failures. Repair SMTP connectivity or credentials before retrying. Expired and superseded messages are skipped. Do not copy email bodies, fragments or authentication data into tickets or logs.
3. In **Users**, choose **Invite user** and enter the name and mailbox. This requires both `users:read` and `users:write`. Invitations create one inactive account with no assignments. Role and group approval remain separate. Use the user detail page to check expiry, resend or cancel. Resend invalidates the old link and reuses the same record. Cancellation leaves an inactive record. Duplicate addresses cannot be invited.
4. The recipient opens the latest link within 24 hours, sets a password and completes any required enrollment before signing in. For existing accounts, **End sessions and require password change** requires `users:read` and `users:reset-password`. Privileged targets retain the ordinary human approval and five-minute freshness requirements.
5. For upstream linking, enable an OIDC registration with a stable issuer and support for fresh login and the validated ID token claim `auth_time`. The user must finish within five minutes. Check the issuer binding and provider status if authentication fails.

### Compatibility and integration

The ordinary portal uses interactive cookies and antiforgery-protected forms. Existing 1.x `/Account/Passkeys`, `/Account/AccessRequests`, sign-in and `/api/me` paths remain available with their existing authorization boundaries. The Users administration endpoints are additive. Deploy the new issuer before exposing the new controls.

### Complete an invitation

The [local authentication baseline](local-authentication.md) determines the enrollment steps. Use the same HTTPS browser throughout.

| Baseline | After choosing a password |
| --- | --- |
| `Password` | Sign in with the new password. |
| `Mfa` | Scan the QR code or enter the key in an authenticator app. Submit the six-digit code. Wait for a new code before signing in. Generate offline recovery codes in **Authenticator and recovery codes**. |
| `Passkey` | Choose **Create passkey and activate**. Complete user verification on the device, then sign in with that passkey. Register a backup once signed in. |

Complete the second step within three minutes. If a prompt fails or expires, reopen the latest email and restart. Remove any unconfirmed entry from the device. If the invitation expired, ask an administrator to resend it. Cancellation or resend invalidates an unfinished setup. While verification is pending the account has no usable password, factor, session or application access.

Activation and mandatory password changes always require a separate sign-in. Application-specific requirements may be stronger than the baseline. Enroll the additional factor through My Account before starting that application. Emergency administrator recovery stays separate.
