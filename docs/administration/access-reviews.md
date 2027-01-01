# Access reviews

Use **Access reviews** to check existing assignments. For example, a support engineer might have a temporary direct role and the same permission through a finance group. Review each assignment separately. Removing one may leave the other in effect.

## Set up a review

Use a human account in Management Web with a client authorized for the [Admin API](../security/administrative-client-access.md). Both the client and the signed-in user need all five read permissions.

- `users:read`
- `groups:read`
- `roles:read`
- `applications:read`
- `application-permissions:read`

Reviewers need `roles:assign` or, for a business application, ownership of every active permission registry behind the client. Ownership can be direct or through manual membership of the owner group. Clients with an administrative resource require an administrator. A registry maintainer alone does not qualify. Reviewers see only items assigned to them in **My inbox**. Losing ownership or required permissions removes access.

Coordinators also need `roles:assign` and `audit-logs:read` to create, launch, reassign, close and export reviews. Local removals require a currently unrestricted administrator, a human sign-in within five minutes and explicit acknowledgement. The service checks `roles:assign` for direct roles, `groups:manage-members` for manual membership and `applications:write` for client resource grants.

1. Choose **Coordinate reviews** or use **Start review** in an application's **Effective access** view. Choose the application, role or group and optionally a reviewer. Set a future deadline in local time. Leave the repeat interval at zero for a single review.
2. Select **Create draft**. No assignments have been captured yet. Check the target and deadline, then select **Launch review**. If the target changed or the deadline passed, cancel the draft and create a new one.
3. Check how many items need a reviewer. Open an undecided item with **Inspect** to assign or change its reviewer. The history preserves the previous assignment.
4. In **My inbox**, choose a review and filter by item status. Open an item with Enter. Compare the original and current paths, other affected clients, expiry and permissions that would remain. Escape returns focus to the same item.
5. Give a short reason without credentials or personal details. **Retain** leaves the grant and expiry unchanged. **Request removal** records the decision. Live access continues until removal or normal expiry.

## What launch captures

The inventory uses the same active permission and source rules as Effective access. It records the scope, capture time, principal, source, assignment identifier, precondition and impact. A manual membership mapping to multiple roles is one item. A direct role, an OIDC contribution, a SCIM contribution and a machine grant are separate items. A shared role or membership may affect clients outside the selection. Only assignments with a path into the selected scope are included.

Items have stable IDs. Later changes leave the original evidence intact. Expired, replaced or changed assignments require a fresh review. Cancel an obsolete review to preserve its history before launching a replacement. A second launch of the same draft is rejected.

## Finish or recover a review

| Status | Coordinator action |
| --- | --- |
| Undecided | Assign an eligible reviewer or follow up with the current one. |
| Retained | No further action. A temporary grant still expires on schedule. |
| Pending removal | Inspect the impact and choose **Approve removal**. Sign in again if prompted. |
| At source | For SCIM or OIDC, change membership upstream and wait for reconciliation. Use the owning administration workflow for protected groups, mixed client grants or administrative resources. Select **Verify source removal** once the assignment is gone. |
| Failed | Refresh and compare the evidence. A changed assignment requires a new review. |
| Resolved | Inspect the recorded result for any permissions still provided by independent assignments. |

If a request is interrupted, reload before retrying. A replay of a resolved item never deletes a replacement. A conflict leaves live access unchanged. A source contribution still present prevents verification, even when its permissions are temporarily inactive. Check access with a newly issued token. Existing tokens follow their normal lifetime and enforcement rules.

Choose **Complete review** when all items are retained or resolved. Completion and cancellation both stop decisions. **Download evidence** exports the entire review across all pages as JSON with item IDs, snapshots, reviewer IDs, decisions, reasons, timestamps, outcomes, totals and audit references. Store this file as sensitive administrative data. Use a JSON reader and preserve strings as data when importing into a spreadsheet.

## Recurrence and reminders

A positive repeat interval schedules a new snapshot every 1 to 3650 days from the first launch in UTC. Each cycle gets the original time allowed from launch to deadline. Completing a cycle keeps the schedule running. Pause or resume on the original review. Pausing leaves open work intact. Cancelling the original review stops its schedule.

After downtime or a pause, the worker takes one fresh snapshot for the latest missed occurrence and keeps the original cadence for the next run. An unavailable target pauses the schedule. An ineligible default reviewer leaves the next cycle unassigned. Deadlines only flag overdue work.

Configure [access request email](users-and-roles.md#access-request-email) for delivery. The worker queues one assignment notice and at most one reminder in the last 24 hours and one overdue notice per reviewer per cycle. It rechecks active work, eligibility and the verified address before sending. The message links to the gated inbox. Check [delivery history](users-and-roles.md#inspect-and-retry-email-deliveries) to retry failed deliveries.

## Upgrade and API

Back up the database and run the existing migrator through `20270101090427_AddAccessReviews` before deploying the updated API and Management Web. The migration adds empty review tables, indexes and nullable mail references. Existing grants are unchanged. No reviews or schedules start on upgrade. Preserve exported evidence before any schema rollback.

The additional Admin API routes are under `/api/admin/access-reviews`. Use the OpenAPI schemas for the request bodies. Creation accepts an ISO 8601 deadline with offset. Responses use Unix seconds for review times. Send the latest review revision for lifecycle actions and the item revision for assignment, decision or removal. A conflict requires a refresh. Evidence is available from `GET /api/admin/access-reviews/{id}/evidence`. Existing [1.x integration contracts](../reference/compatibility.md) continue to apply.
