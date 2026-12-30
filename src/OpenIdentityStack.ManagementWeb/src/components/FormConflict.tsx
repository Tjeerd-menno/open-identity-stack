import { Alert, Button, Group, Stack, Text } from '@mantine/core';
import type { useSyncedForm } from '@/lib/use-synced-form';

// Only compare public server values. Never duplicate draft inputs such as a client secret.
const labels = new Map([
  ['displayName', 'Display name'], ['name', 'Group name'], ['description', 'Description'],
  ['manifestBaseUrl', 'Manifest base URL'], ['clientId', 'Client ID'], ['scopes', 'Scopes'],
]);

export function FormConflict({ conflict }: { conflict: ReturnType<typeof useSyncedForm> }) {
  if (!conflict) return null;
  return <Alert color="yellow" title="This record changed while you were editing" role="alert">
    <Stack gap="xs">
      <Text size="sm">Compare the latest saved values with your draft below. Keeping your edits updates fields you left unchanged.</Text>
      {conflict.changes.map(({ key, value }) => labels.has(key) &&
        <Text size="sm" key={key} style={{ overflowWrap: 'anywhere' }}><strong>{labels.get(key)}</strong> {value || 'Empty'}</Text>)}
      <Group gap="xs">
        <Button type="button" onClick={conflict.keepEdits}>Keep my edits</Button>
        <Button type="button" variant="default" onClick={conflict.reload}>Discard edits and reload</Button>
      </Group>
    </Stack>
  </Alert>;
}
