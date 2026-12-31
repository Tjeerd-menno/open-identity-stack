import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { useMediaQuery } from '@mantine/hooks';
import {
  ActionIcon,
  Alert,
  Box,
  Button,
  Flex,
  Group,
  SegmentedControl,
  Select,
  SimpleGrid,
  Stack,
  Text,
  TextInput,
} from '@mantine/core';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useId, useRef, useState } from 'react';
import type { OwnerType, PermissionManifestPermission } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { api, getApiErrorMessage } from '@/lib/api';
import { useOwner, validOwnerId } from './useOwner';
import { focusInvalidField } from '@/lib/focus-invalid-field';
import { PrincipalSearch } from './PrincipalSearch';

type DraftPermission = { id: string; key: string; displayName: string; category: string };

function hasPermissionData(row: DraftPermission) {
  return Boolean(row.key.trim() || row.displayName.trim() || row.category.trim());
}

function validateManifest({ mode, endpoint, appId, displayName, version, owner, declared, firstRowId }: {
  mode: 'import' | 'manual'; endpoint: string; appId: string; displayName: string;
  version: string; owner: string; declared: DraftPermission[]; firstRowId: string;
}) {
  const errors: Record<string, string> = {};
  if (mode === 'import') {
    const url = URL.canParse(endpoint.trim()) ? new URL(endpoint.trim()) : null;
    if (!url || !['https:', 'http:'].includes(url.protocol) || url.search || url.hash ||
      !url.pathname.endsWith('/.well-known/permissions')) {
      errors.endpoint = 'Enter an HTTP or HTTPS URL ending in /.well-known/permissions without a query or fragment.';
    }
  } else {
    if (!/^[a-z][a-z0-9-]{2,62}$/.test(appId.trim())) {
      errors.appId = 'Use 3–63 lowercase letters, digits or hyphens. Start with a letter.';
    }
    if (!displayName.trim()) errors.displayName = 'Enter the application’s display name.';
    if (!version.trim()) errors.version = 'Enter a manifest version, for example 1.0.0.';
    if (!owner) errors.owner = 'Enter the owner’s ID.';
    const keys = new Set<string>();
    for (const row of declared) {
      const key = row.key.trim();
      if (!key) errors[row.id] = 'Enter a permission key or clear this row.';
      else if (!/^[a-z][a-z0-9-]{1,62}:[a-z][a-z0-9-]{1,62}$/.test(key)) {
        errors[row.id] = 'Enter a resource and action separated by a colon, for example orders:read.';
      } else if (keys.has(key)) errors[row.id] = 'This key is already in the manifest.';
      keys.add(key);
    }
    if (!declared.length) errors[firstRowId] = 'Enter at least one permission key.';
  }
  return errors;
}

function OwnerStatus({ ownerType, owner, result }: {
  ownerType: OwnerType; owner: string; result: ReturnType<typeof useOwner>;
}) {
  const { canRead, lookup } = result;
  if (!canRead) return `You can’t look up this ${ownerType}. Verify the ID independently. Directory IDs are UUIDs.`;
  if (!owner) return `Choose a ${ownerType} above or paste its ID.`;
  if (!validOwnerId(owner)) return 'Only directory UUIDs can be checked. Verify this ID independently.';
  if (lookup.isError) return <>Could not verify the owner. Check the ID or{' '}
    <Button size="xs" variant="subtle" loading={lookup.isFetching} onClick={() => void lookup.refetch()}>
      Retry owner lookup
    </Button></>;
  if (lookup.isPending) return 'Checking owner…';
  return <><bdi>{lookup.data}</bdi> · <bdi>{owner}</bdi></>;
}

function ManifestOwnerFields({ ownerType, ownerId, setOwnerType, setOwnerId, error }: {
  ownerType: OwnerType; ownerId: string; setOwnerType: (type: OwnerType) => void; setOwnerId: (id: string) => void; error?: string;
}) {
  const owner = ownerId.trim();
  const result = useOwner(ownerType === 'user' ? 'User' : 'Group', owner);
  return <>
    <SimpleGrid cols={{ base: 1, xs: 2 }}>
      <Select
        label="Owner type"
        data={[
          { value: 'group', label: 'Group' },
          { value: 'user', label: 'User' },
        ]}
        allowDeselect={false}
        value={String(ownerType)}
        onChange={(value) => {
          if (value && value !== ownerType) {
            setOwnerType(value as OwnerType);
            setOwnerId('');
          }
        }}
      />
      {result.canRead && <PrincipalSearch key={ownerType} type={ownerType} onSelect={setOwnerId} />}
    </SimpleGrid>
    <TextInput
      label="Owner ID"
      placeholder="User or group UUID"
      error={error}
      required
      value={ownerId}
      onChange={(event) => setOwnerId(event.currentTarget.value)}
    />
    <Text size="sm" role="status" style={{ overflowWrap: 'anywhere' }}>
      <OwnerStatus owner={owner} ownerType={ownerType} result={result} />
    </Text>
  </>;
}

export function RegisterManifestModal({ onClose }: { onClose: (id?: string) => void }) {
  const queryClient = useQueryClient();
  const [mode, setMode] = useState<'import' | 'manual'>('import');
  const initialPermissionId = useId();
  const nextPermissionId = useRef(1);
  const createEmptyPermission = () => ({
    id: `${initialPermissionId}-${nextPermissionId.current++}`,
    key: '',
    displayName: '',
    category: '',
  });

  const [endpoint, setEndpoint] = useState('');
  const [appId, setAppId] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [version, setVersion] = useState('1.0.0');
  const [ownerType, setOwnerType] = useState<OwnerType>('group');
  const [ownerId, setOwnerId] = useState('');
  const [permissions, setPermissions] = useState<DraftPermission[]>(() => [{
    id: `${initialPermissionId}-0`,
    key: '',
    displayName: '',
    category: '',
  }]);
  const [error, setError] = useState<string | null>(null);
  const [showErrors, setShowErrors] = useState(false);
  const narrow = useMediaQuery('(max-width: 24em)');
  const fields = useRef<HTMLDivElement>(null);
  const owner = ownerId.trim();
  const declared = permissions.filter(hasPermissionData);
  const dirty = [endpoint, appId, displayName, ownerId, version !== '1.0.0', ownerType !== 'group', declared.length].some(Boolean);
  const draft = useDraftDismissal(dirty, () => onClose(), 'Discard manifest draft?');

  const finish = (id: string) => {
    void queryClient.invalidateQueries({ queryKey: ['application-permissions'] });
    onClose(id);
  };

  const importMutation = useMutation({
    mutationFn: () => api.applicationPermissions.importPermissionManifestFromEndpoint(endpoint.trim()),
    onSuccess: (response) => finish(response.id),
    onError: (cause) => setError(getApiErrorMessage(cause)),
  });

  const registerMutation = useMutation({
    mutationFn: () => {
      const manifestPermissions: PermissionManifestPermission[] = declared.map((permission) => ({
        key: permission.key.trim(),
        displayName: permission.displayName.trim() || permission.key.trim(),
        category: permission.category.trim() || null,
      }));
      return api.applicationPermissions.registerPermissionManifest({
        manifest: {
          schemaVersion: '1.0.0',
          application: { id: appId.trim(), displayName: displayName.trim(), version: version.trim() },
          permissions: manifestPermissions,
        },
        ownerId: owner,
        ownerType,
      });
    },
    onSuccess: (response) => finish(response.id),
    onError: (cause) => setError(getApiErrorMessage(cause)),
  });

  const setPermissionAt = (index: number, patch: Partial<DraftPermission>) =>
    setPermissions((list) => list.map((item, i) => (i === index ? { ...item, ...patch } : item)));
  const removePermissionAt = (index: number) => {
    const replacement = createEmptyPermission();
    setPermissions((list) => (list.length <= 1 ? [replacement] : list.filter((_, i) => i !== index)));
  };

  const errors = validateManifest({ mode, endpoint, appId, displayName, version, owner, declared, firstRowId: permissions[0].id });

  const submit = () => {
    setError(null);
    setShowErrors(true);
    if (Object.keys(errors).length) {
      focusInvalidField(fields.current);
      return;
    }
    if (mode === 'import') {
      importMutation.mutate();
      return;
    }
    registerMutation.mutate();
  };

  const pending = importMutation.isPending || registerMutation.isPending;

  return (
    <Modal opened {...draft.modal} title="Register permission manifest" centered size="lg">
      <Stack gap="md" ref={fields}>
        <SegmentedControl
          orientation={narrow ? 'vertical' : 'horizontal'}
          fullWidth
          value={mode}
          onChange={(value) => {
            setMode(value as 'import' | 'manual');
            setShowErrors(false);
            setError(null);
          }}
          data={[
            { value: 'import', label: 'Import from endpoint' },
            { value: 'manual', label: 'Register manually' },
          ]}
        />

        {mode === 'import' ? (
          <TextInput
            data-autofocus
            label="Manifest endpoint"
            required
            error={showErrors && errors.endpoint}
            description="Example · https://api.example.com/.well-known/permissions"
            styles={{ description: { overflowWrap: 'anywhere' } }}
            leftSection={<Icon name="download" size={15} />}
            value={endpoint}
            onChange={(event) => setEndpoint(event.currentTarget.value)}
          />
        ) : (
          <>
            <TextInput
              label="Application ID"
              error={showErrors && errors.appId}
              description={!showErrors && 'Start with a letter. Use 3–63 lowercase letters, digits or hyphens.'}
              placeholder="orders-api"
              required
              style={{ fontFamily: 'var(--mw-mono)' }}
              value={appId}
              onChange={(event) => setAppId(event.currentTarget.value)}
            />
            <SimpleGrid cols={{ base: 1, xs: 2 }}>
              <TextInput label="Display name" placeholder="Orders API" required value={displayName}
                error={showErrors && errors.displayName} onChange={(event) => setDisplayName(event.currentTarget.value)} />
              <TextInput label="Manifest version" placeholder="1.0.0" required value={version}
                error={showErrors && errors.version} onChange={(event) => setVersion(event.currentTarget.value)} />
            </SimpleGrid>
            <ManifestOwnerFields ownerType={ownerType} ownerId={ownerId} setOwnerType={setOwnerType} setOwnerId={setOwnerId}
              error={showErrors ? errors.owner : undefined} />

            <Box>
              <Text fw={600} size="sm">
                Declared permissions
              </Text>
              <Stack gap="xs">
                {permissions.map((permission, index) => (
                  <Flex key={permission.id} direction={{ base: 'column', sm: 'row' }}
                    gap="xs" align={{ base: 'stretch', sm: 'flex-start' }}>
                    <TextInput
                      label="Permission key"
                      aria-label={`Permission key ${index + 1}`}
                      error={showErrors && errors[permission.id]}
                      placeholder="orders:read"
                      style={{ flex: 1.2, fontFamily: 'var(--mw-mono)' }}
                      value={permission.key}
                      onChange={(event) => setPermissionAt(index, { key: event.currentTarget.value })}
                    />
                    <TextInput
                      label="Permission name"
                      aria-label={`Permission name ${index + 1}`}
                      placeholder="Read orders"
                      style={{ flex: 1.4 }}
                      value={permission.displayName}
                      onChange={(event) => setPermissionAt(index, { displayName: event.currentTarget.value })}
                    />
                    <TextInput
                      label="Category"
                      aria-label={`Permission category ${index + 1}`}
                      placeholder="Category"
                      style={{ flex: 1 }}
                      value={permission.category}
                      onChange={(event) => setPermissionAt(index, { category: event.currentTarget.value })}
                    />
                    <ActionIcon
                      aria-label={`Remove permission ${index + 1}`}
                      color="gray"
                      variant="default"
                      size="lg"
                      mt={{ sm: '1.5rem' }}
                      disabled={permissions.length <= 1 && !hasPermissionData(permission)}
                      onClick={() => removePermissionAt(index)}
                    >
                      <Icon name="trash-2" size={16} />
                    </ActionIcon>
                  </Flex>
                ))}
              </Stack>
              <Button
                size="xs"
                variant="subtle"
                leftSection={<Icon name="plus" size={14} />}
                mt={6}
                onClick={() => {
                  const permission = createEmptyPermission();
                  setPermissions((list) => [...list, permission]);
                }}
              >
                Add permission
              </Button>
            </Box>
          </>
        )}

        {error && (
          <Alert color="red" role="alert" icon={<Icon name="circle-alert" size={18} />} variant="light">
            {error}
          </Alert>
        )}
        <Group justify="flex-end" gap="sm" mt="xs">
          <Button variant="default" onClick={draft.modal.onClose}>
            Cancel
          </Button>
          <Button loading={pending} onClick={submit}>
            {mode === 'import' ? 'Import manifest' : 'Register permission manifest'}
          </Button>
        </Group>
      </Stack>
      {draft.confirmation}
    </Modal>
  );
}
