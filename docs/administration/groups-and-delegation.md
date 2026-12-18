# Groups and delegation

Groups give you a cleaner way to assign identity context and delegated administration than attaching every permission directly to individual users.

## Typical uses

- map users into operational teams
- assign shared access boundaries
- grant a narrow set of admin permissions to a support or platform subgroup
- model tenant-aware or service-aware administration

## Preview a role mapping

On the group's **Mappings** tab, choose **Add mapping**, select a role and choose **Preview impact** before adding it. For removal, choose **Preview impact** beside an existing role mapping. The preview lists active members who would gain or lose permissions, accounting for direct roles and other group mappings. Claim mappings are outside this calculation. See [permission change previews](users-and-roles.md#preview-a-permission-change) for the read permissions and scope.

## Recommended workflow

1. create the group
2. add members
3. define the roles or permission mappings the group should carry
4. validate effective access with a non-admin test account

## What to avoid

- groups that duplicate every role one-for-one
- groups whose purpose is unclear to future operators
- unreviewed inheritance that slowly becomes global access
