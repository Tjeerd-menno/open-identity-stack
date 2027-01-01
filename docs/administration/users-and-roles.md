# Users and roles

OpenIdentityStack separates identity records from administrative permissions so teams can manage user lifecycle and platform access cleanly.

## Common tasks

- create or disable a user
- reset a password
- assign roles
- review effective permissions
- [review existing assignments and verify removals](access-reviews.md)

## Request temporary access

Choose **Request temporary access** on the sign-in page or open `/Account/AccessRequests` on the identity server. Sign in with the account that needs access. Select an active custom role, enter 5 to 1440 minutes and explain why you need it in up to 250 characters. Use a task reference and keep secrets out of the justification.

The picker excludes system roles, unrestricted roles, roles you already hold directly or through groups, and roles with a pending request. All signed-in active users can see the names of eligible custom roles. Submitting a request grants no permissions.

Return to **My requests** and choose **Refresh status** to check the decision. An approval starts the requested duration at review time. Sign in again to pick up the grant. The scheduled expiry in your history remains visible even if an administrator revokes the grant early.

## Review access requests

Open **Access requests** in the management console. The queue requires all three permissions `users:read`, `roles:read` and `roles:assign`. Review the requester, duration and justification, then inspect the current role permissions. Choose **Approve** or **Deny** and confirm the decision. Both actions require an unrestricted human administrator authenticated within the past five minutes. A different administrator must review your own requests.

Decisions are final. Denial leaves existing access unchanged. If a role becomes ineligible before approval, deny the obsolete request. Revoke approved access under **Users → Roles**. Check audit entries for `AccessRequest.Submitted`, `AccessRequest.Approved`, `AccessRequest.Denied` and blocked reviews.

Apply the `AddRoleAccessRequests` migration after `AddTemporaryRoleExpiry` before deploying this feature. Dropping the requests table removes the history and pending queue. Previously granted roles retain their expiry.

## Access request email

Apply `AddAccessRequestEmails` followed by `AddAccessMailSettings` before deploying the updated API. Open **Email notifications** at `/settings/email` in the management console. Viewing the page requires `system:settings`. Saving or sending a test also requires explicit approval by an unrestricted human administrator authenticated within the past five minutes.

1. Leave delivery paused while setting up a relay. Enter the SMTP host, port (usually 587) and sender address. STARTTLS is required. Leave the username blank if the relay does not need authentication.
2. Use **Add recipient** to add reviewer addresses or a distribution list. Supply 1–100 addresses. Use **Remove** to drop a recipient.
3. Enter the full HTTPS links to the management queue (`/access-requests`) and account history (`/Account/AccessRequests`). Exclude credentials, query strings and fragments.
4. Choose **Save settings** and confirm. Select one saved reviewer mailbox and choose **Send test email**. This sends a single message even while delivery is paused. Relay acceptance does not guarantee inbox delivery. Check the mailbox and spam filter.
5. Turn on **Enable email delivery**, save and confirm. The next request and worker poll use the new settings without restarting the API.

The [email environment variables](../configuration/environment-variables.md) provide initial values. After the first save, the database configuration takes precedence across replicas. A blank password retains the previous credential for an unchanged host, port and username. A retained deployment password still comes from the environment, so keep that configuration consistent across replicas. To rotate credentials, enter a replacement. To remove them, clear the username and save. New passwords use ASP.NET Core Data Protection. Preserve and secure the shared key ring when moving or restoring the database.

Email is off by default. When enabled, new submissions notify each configured review mailbox separately. Keep the distribution list current as administrators change. Receiving an alert does not grant permission to review requests. Approval and denial notices go to the requester's account email at delivery time. Messages include the submission time, duration and reference, with scheduled expiry for approvals. Role names and justifications stay in the signed-in pages.

The API saves the delivery queue with the request or decision. Workers poll every 15 seconds and retry failures after 1, 2, 4, 8, 16, 32 and then 64 minutes until delivered. A restart after SMTP acceptance but before recording success can cause a duplicate. Disabling email pauses pending access notifications and stops new ones from being queued. Removing a review mailbox from configuration prevents later retries to that address.

To check deployment, submit a test request using a controlled account. Check the reviewer inbox and follow the link. Deny the request, then check the account inbox and sign in to confirm the status. Use a second request for a short-lived test role to verify approval and expiry.

## Customize email templates

Apply `AddAccessMailTemplates` after `AddEmailDeliveryHistory`. Existing notifications keep their default wording until an administrator saves a template. Open **Email notifications → Email templates** with `system:settings`.

1. Choose **New request** for reviewers or **Approved** or **Denied** for requesters.
2. Edit the single-line subject (up to 200 characters) and plain-text body (up to 8,000 characters). Select a field to insert it at the cursor. The preview updates automatically with a sample 60-minute request, UTC dates and your saved page links. Example links appear if you have not configured the URLs yet.
3. Choose a saved reviewer mailbox and **Send test email**. The subject starts with `[Test]`. This uses the current draft and works while automatic delivery is paused. It does not publish the draft.
4. Choose **Save template** to publish. Saving and testing require confirmation by an unrestricted administrator authenticated within the past five minutes. The worker uses the published version at delivery time, including for previously queued notifications.

| Field | Availability | Value |
| --- | --- | --- |
| `{{request_id}}` | All | Request reference |
| `{{submitted_at}}` | All | Submission time in UTC |
| `{{duration_minutes}}` | All | Requested minutes |
| `{{review_url}}` | New request | Administrator review queue |
| `{{account_url}}` | Approved, denied | Requester's status page |
| `{{expires_at}}` | Approved | Scheduled expiry in UTC |

Use the fields exactly as shown. Role names and justifications are unavailable. Keep secrets and personal details out of the template. **Discard edits** returns to the saved version. **Restore default** loads the original wording into the editor. Save to publish the restored wording.

Test sends appear in **Delivery history**. If a template test fails, the API keeps an encrypted copy of that rendered sample for an explicit retry. The worker clears it on success or when the recipient is skipped. The history page does not display the content.

## Compare and restore email templates

Apply `AddMailTemplateVersions` after `AddAccessMailTemplates`. Finish updating all API replicas before editing templates. The migration copies each existing published template into version 1. For untouched templates, version 1 is the built-in wording. Earlier edits, authors and dates cannot be reconstructed.

1. Open **Email notifications → Email templates**, select the notification type, then choose **Version history**. Viewing history requires `system:settings`.
2. Select an **Earlier version** and a **Later version**. The comparison starts with the previous and current versions. Deletions are struck through on the left and additions are underlined on the right. The comparison uses the original subject and message body, including field names.
3. Check the version numbers, publisher IDs and times. A restored version also identifies its source. Use **Back to editor** to return to any unsaved edits. Save or discard them before restoring.
4. Choose **Restore version** for the earlier selection. Confirm the operation as an unrestricted human administrator authenticated within the past five minutes. If another administrator published changes, reload and compare again before retrying.

Restoring publishes the selected subject and body as a new version. All prior versions remain available. The next delivery uses the restored wording, including for queued access notifications. To undo a restore, restore the version that was current immediately before it. The audit log records `EmailTemplate.Restored` with the source version and new revision.

## Inspect and retry email deliveries

Apply `AddEmailDeliveryHistory` after `AddAccessMailSettings` before updating the API. This migration keeps existing pending messages and failure counts. Earlier versions deleted successful deliveries and did not store error details, so historical successes and earlier errors are unavailable.

Open **Email notifications → Delivery history** with `system:settings`. Filter by status and choose **Inspect**. The page refreshes every 15 seconds. Each row represents one notification to one recipient, including test emails. The details show timestamps, failure count, the last sanitized error and the next automatic retry when applicable.

- **Pending** means queued or being processed.
- **Sent** means the SMTP relay accepted the email. Check the relay for bounces or inbox delivery issues.
- **Failed** means the last attempt failed. Check the error before retrying. Test emails require a manual retry.
- **Skipped** means the recipient or request was no longer eligible.

Choose **Retry delivery** to move an eligible failed message back to the queue. Confirm with an unrestricted administrator account authenticated within five minutes. The worker uses current settings and checks the recipient again. Access notifications require delivery to be enabled. Test emails can be retried while delivery is paused. The audit log records retry decisions.

Delivery history contains recipient addresses. Access request rows are removed when the associated request is deleted. Test email records have no automatic expiry. The history omits message bodies, justifications, passwords and raw relay responses.

## Grant just-in-time access

Open **Users**, choose an active user, then open **Roles**. Select an active role and change **Access duration** from **Permanent** to a duration between 5 minutes and 24 hours. Enter a short reason such as an incident reference. Avoid secrets and personal details because the reason goes into the audit log.

Choose **Grant temporary access** and confirm the approval. This requires `roles:assign` and an unrestricted human administrator authenticated within the last five minutes. The API accepts a single-line reason of up to 250 characters and a duration in whole minutes at `POST /api/admin/users/{userId}/roles/{roleId}/temporary`.

The user may need to sign in again to receive new permissions. Newly issued access and ID tokens are capped at the earliest temporary role expiry. Remove the role from the same tab to revoke it early. Other roles and group memberships can still grant the same permissions.

Expired assignments stop contributing immediately without a cleanup job. A new assignment can reuse the expired row. An existing direct grant must be removed before its duration can change.

## Preview a permission change

Open the role's **Permissions** tab. Select a permission to add and choose **Preview impact**, or use **Preview impact** next to an existing permission to review its removal. The preview leaves the role unchanged.

The list shows each affected active user and the exact permissions they would gain or lose. It includes direct and group assignments, expands wildcards against the current platform and active application catalogs, and omits permissions retained through another grant. Results describe effective permissions before client ceilings. They do not predict access to a particular application.

The preview requires `roles:read`, `groups:read`, `users:read` and `application-permissions:read`. Refresh the preview if assignments change. Saving still requires the usual permissions and approvals.

## Role design guidance

Start with a small set of platform roles such as:

- full platform administrator
- user administrator
- client administrator
- service account administrator
- read-only auditor

Keep day-to-day operator roles narrower than `super-admin`.

## Role management permissions

- `roles:read` opens the role list and details in Management Web.
- `roles:write` allows creating and editing roles, not deleting them.
- `roles:delete` allows deleting a custom role by ID. To delete from Management Web, also grant `roles:read`.

Both `roles:*` and `*` include these permissions. System roles cannot be deleted.

## Permissions you can model

The product currently defines permission families for:

- users
- roles
- groups
- service accounts
- service permissions
- sessions
- providers
- clients
- audit logs
- system settings and metrics

Document which roles your organization uses for each operational duty before broadening access.
