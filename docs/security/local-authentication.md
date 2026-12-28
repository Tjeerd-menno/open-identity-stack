# Local sign-in and recovery

## Deployment

1. Back up the database and Data Protection keys. Run the normal database migrator through `20261228182339_NativeLocalAuthentication` before updating the API. It adds session evidence, the passwordless flag, relying party metadata and tables for challenges and recovery verifiers. Existing users retain their credentials. All replicas need the same Data Protection key ring and application name. Protect the ring separately at rest and synchronize replica clocks.
2. Keep the existing certificate-based [emergency administrator](administrator-mfa.md#bootstrap-and-emergency-access) available and test it separately. Choose local authentication as the default for routine local sign-in. Use the same public HTTPS origin on every replica. Preserve the host and scheme through trusted proxies.
3. Enroll factors **before** tightening the baseline. A user without a qualifying factor cannot start an ordinary session under a strict baseline. A password baseline with application-specific requirements supports staged rollout and enrollment. Test the enrollment page on the issuer before enforcement. New users can complete [invitation setup](my-account.md#complete-an-invitation) under any baseline without an existing session.
4. Configure the API, restart all replicas together and verify each client. The following example permits password sign-in for ordinary clients, requires MFA for `payroll` and requires a user-verified passkey for `operations`.

```json
{
  "Passkeys": { "Origin": "https://issuer.example.com" },
  "LocalAuthentication": {
    "Baseline": "Password",
    "Applications": {
      "payroll": "Mfa",
      "operations": "Passkey"
    }
  },
  "AdministrativeMfa": { "AllowLocalPasskeys": true }
}
```

Use exact client IDs and the values `Password`, `Mfa` or `Passkey`. An override may only strengthen or match the baseline. A verified passkey meets all three levels. A password with TOTP meets the first two. The pre-existing trusted provider and emergency checks remain separate. With no new settings the 1.x password and federation flows, OAuth parameters and machine grants continue unchanged. Existing tickets without method evidence work only under the implicit password default. Explicit policy may require a new sign-in.

The server checks evidence at authorization, code exchange and refresh. Silent requests needing stronger evidence return `interaction_required`. Restart interactive authorization when an older grant returns `invalid_grant`. Refresh preserves the original human authentication time. Tightening policy does not recall ordinary access tokens already issued. Revoke affected sessions if immediate invalidation is needed.

## Authenticator setup

1. Sign in at `/Account/Authenticator`, confirm the current password or use a recent passkey sign-in and choose **Set up authenticator**.
2. Scan the locally generated QR code or enter the displayed manual key in an offline authenticator. Enter a six-digit code within three minutes. The key is shown once. Until confirmation the existing factor remains unchanged.
3. Sign in again. For a password-level application select **Use an authenticator or recovery code** to establish MFA. A client requiring MFA prompts automatically after the password. Wait for a new code if the current one was just used.
4. Open `/Account/Authenticator`, confirm your credentials and choose **Replace all recovery codes**. Store the eight single-use codes offline. The page shows the remaining count. A new set invalidates the previous one.

ASP.NET Core Identity validates the six-digit RFC 6238 codes with 30-second periods and its bounded clock tolerance. A shared, keyed replay marker prevents concurrent acceptance across replicas. The issuer stores the protected seed and a digest of each high-entropy recovery code. A failed, cancelled or expired prompt requires starting again. Check clock synchronization and wait for the login rate limit to clear after repeated attempts. Never include a seed, code, QR image, cookie or assertion in support records.

## Lost authenticator

If you also forgot the password, first complete [mailbox recovery](my-account.md#password-and-recovery). It preserves the authenticator and unused offline codes. Enter the password with the authenticator option selected. Under **Lost your authenticator?** enter one unused code. The resulting three-minute browser challenge can only replace the authenticator. It has no authenticated principal, token privileges or approval rights. Cancellation or timeout leaves the old factor active and the redeemed code spent. Confirm the new seed, sign in again and issue a new recovery set. Replacement retires the old seed, previous codes and prior sessions. Removal is blocked when it would leave a required factor unavailable.

If no codes remain, an independent administrator verifies ownership out of band. The Admin API client must have the `users:reset-authenticator` permission in its ceiling. The approving human must hold the unrestricted grant, have authenticated within five minutes and acknowledge the operation. Self-approval and the emergency target are excluded. Use a short ticket reference as the reason.

```http
POST /api/admin/users/{userId}/reset-authenticator HTTP/1.1
Authorization: Bearer <administrative-access-token>
X-OIS-Administrative-Approval: acknowledge
Content-Type: application/json

{"reason":"Verified help desk ticket 123"}
```

Deliver the returned `recoveryCode` once through a verified private channel. It expires in five minutes and replaces any prior code set. The user must still prove the password. Review `Recovery.Assisted`, `Recovery.AssistedDenied`, `Recovery.Redeemed` and `Totp.Activated` in the audit. An abandoned assisted reset leaves the authenticator active. This procedure applies to password plus TOTP accounts. Passwordless users need a retained [backup passkey](passkeys.md).

## Local administrator rehearsal

Bootstrap a separate active routine account using the existing user and role management workflow. Grant only the intended permissions and approve the Management Web client entitlement and ceiling. Enroll two passkeys, verify both in separate browser sessions, then explicitly enable `AdministrativeMfa__AllowLocalPasskeys=true`. Keep the emergency account separate. With federation unavailable, open Management Web and choose **Sign in with a passkey**. Complete device verification and revoke a disposable session for which the account has permission. For a privileged approval, acknowledge the operation within five minutes of actual sign-in. At 301 seconds repeat interactive authentication even after refresh.

The approved proof binds to the HTTPS origin and requires user verification on a discoverable WebAuthn credential. Device PINs and biometrics can qualify. Synced credentials can qualify too. This policy does not attest hardware provenance, require non-exportable keys or certify a particular assurance level. Password, TOTP and recovery alone cannot establish administrative MFA. Withdrawing opt-in or changing the approved origin prevents earlier local administrative evidence from passing issuance, refresh and API checks. Revoke affected sessions before re-enabling trust.

The migration is additive. Retain the new schema and credentials on rollback. An older API cannot sign in passwordless accounts reliably or enforce the new policies. Keep an emergency path and avoid rolling back to a version that lacks these checks after enrollment.
