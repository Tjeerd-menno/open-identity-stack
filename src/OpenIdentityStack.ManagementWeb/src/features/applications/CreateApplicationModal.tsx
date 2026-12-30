import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { Alert, Box, Button, Checkbox, Group, Select, Stack, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { focusInvalidField } from '@/lib/focus-invalid-field';
import { notifications } from '@mantine/notifications';
import { Link } from 'react-router';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ApplicationProfile, ApplicationProfilePolicy } from '@openidentitystack/admin-api-client';
import { ErrorState } from '@/components/primitives';
import { Icon } from '@/components/Icon';
import { UriList } from '@/components/UriList';
import { api, getApiErrorMessage } from '@/lib/api';
import { PROFILE_LABELS } from './profile-labels';

export function CreateApplicationModal({ onClose }: { onClose: () => void }) {
  const queryClient = useQueryClient();

  const policiesQuery = useQuery({
    queryKey: ['application-profile-policies'],
    queryFn: () => api.applications.getApplicationProfilePolicies(),
    staleTime: 5 * 60_000,
  });

  const form = useForm({
    initialValues: {
      displayName: '',
      clientId: '',
      profile: 'Web' as ApplicationProfile,
      redirectUris: [''],
      postLogoutRedirectUris: [''],
      allowRefreshTokens: true,
    },
    validate: {
      displayName: (value) => (value.trim() ? null : 'Required'),
      clientId: (value) => (value.trim() ? null : 'Required'),
    },
  });

  const policies = policiesQuery.isSuccess ? policiesQuery.data.filter((item) => item.isSelectable) : [];
  const policy = policies.find((item) => item.applicationProfile === form.values.profile);

  const mutation = useMutation({
    mutationFn: (selected: ApplicationProfilePolicy) => {
      const redirectUris = selected.requiresRedirectUris ? form.values.redirectUris.map((uri) => uri.trim()).filter(Boolean) : [];
      const postLogoutRedirectUris = selected.requiresRedirectUris ? form.values.postLogoutRedirectUris.map((uri) => uri.trim()).filter(Boolean) : [];
      const grants = new Set(selected.defaultGrantTypes);
      const scopes = new Set(['openid', 'profile', 'email']);
      if (form.values.allowRefreshTokens && grants.has('authorization_code')) {
        grants.add('refresh_token');
        scopes.add('offline_access');
      }
      return api.applications.createApplication({
        clientId: form.values.clientId.trim(),
        displayName: form.values.displayName.trim(),
        profile: selected.applicationProfile,
        clientType: selected.defaultClientProfile,
        allowedGrantTypes: [...grants],
        allowedScopes: [...scopes],
        redirectUris,
        postLogoutRedirectUris,
        requirePkce: selected.defaultRequirePkce,
        requireConsent: selected.defaultRequireConsent,
      });
    },
    onSuccess: (created) => {
      notifications.show({
        color: 'green',
        title: `Created application ${created.clientId}`,
        message: <Link to={`/applications/${created.id}`}>Open configuration</Link>,
      });
      void queryClient.invalidateQueries({ queryKey: ['applications'] });
      onClose();
    },
  });

  const submit = form.onSubmit((_, event) => {
    if (!policy) return;
    if (policy.requiresRedirectUris && form.values.redirectUris.every((uri) => !uri.trim())) {
      form.setFieldError('redirectUris', 'At least one redirect URI is required for this profile.');
      focusInvalidField(event?.currentTarget ?? null);
      return;
    }
    mutation.mutate(policy);
  });

  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard application draft?');
  return (
    <Modal opened {...draft.modal} title="Create application" centered size="lg">
      <form onSubmit={submit}>
        <Stack gap="md">
          {mutation.isError && (
            <Alert color="red" icon={<Icon name="circle-alert" size={18} />} variant="light">
              {getApiErrorMessage(mutation.error)}
            </Alert>
          )}
          <TextInput data-autofocus label="Display name" placeholder="Northwind Web" required {...form.getInputProps('displayName')} />
          <TextInput
            label="Client ID"
            placeholder="northwind-web"
            required
            {...form.getInputProps('clientId')}
          />
          {policiesQuery.isPending ? (
            <Text role="status">Loading application profiles…</Text>
          ) : !policies.length ? (
            <ErrorState message={policiesQuery.isError ? getApiErrorMessage(policiesQuery.error) : 'No application profiles are available.'}
              onRetry={() => void policiesQuery.refetch()} />
          ) : (
            <Select
              label="Application profile"
              description={policy?.applicationProfile === 'Web'
                ? 'For sites where a server handles sign-in, such as a customer portal.'
                : policy?.applicationProfile === 'SinglePage'
                  ? 'For apps that sign in directly in the browser, such as a JavaScript dashboard.'
                  : undefined}
              placeholder="Choose a profile"
              required
              allowDeselect={false}
              data={policies.map((item) => ({ value: item.applicationProfile, label: PROFILE_LABELS[item.applicationProfile] ?? item.applicationProfile }))}
              value={policy?.applicationProfile ?? null}
              onChange={(value) => value && form.setFieldValue('profile', value as ApplicationProfile)}
            />
          )}

          {policy?.requiresRedirectUris ? (
            <>
              <UriList
                label="Redirect URIs *"
                values={form.values.redirectUris}
                onChange={(values) => form.setFieldValue('redirectUris', values)}
                placeholder="https://app.example.com/callback"
                error={form.errors.redirectUris as string | undefined}
              />
              <UriList
                label="Post-logout redirect URIs"
                values={form.values.postLogoutRedirectUris}
                onChange={(values) => form.setFieldValue('postLogoutRedirectUris', values)}
                placeholder="https://app.example.com/signed-out"
              />
            </>
          ) : policy?.applicationProfile === 'MachineToMachine' && (
            <Alert color="blue" icon={<Icon name="server" size={18} />} variant="light">
              Machine-to-machine clients use <code style={{ fontFamily: 'var(--mw-mono)' }}>client_credentials</code> and never redirect a user, so no redirect URIs are needed.
            </Alert>
          )}

          {policy && (
            <Box p="md" style={{ background: 'var(--mw-surface-sunken)', border: '1px solid var(--mw-border)', borderRadius: 'var(--mantine-radius-md)' }}>
              <Text c="dimmed" fw={600} mb="xs" size="xs" tt="uppercase" style={{ letterSpacing: '0.04em' }}>
                Profile defaults
              </Text>
              <Stack gap={6}>
                <Group justify="space-between">
                  <Text c="dimmed" size="sm">
                    Client type
                  </Text>
                  <Text fw={600} size="sm">
                    {policy.defaultClientProfile}
                  </Text>
                </Group>
                <Group justify="space-between">
                  <Text c="dimmed" size="sm">
                    Grant types
                  </Text>
                  <Text className="mw-mono" fw={600} size="sm">
                    {policy.defaultGrantTypes.join(', ')}
                  </Text>
                </Group>
                <Group justify="space-between">
                  <Text c="dimmed" size="sm">
                    PKCE
                  </Text>
                  <Text fw={600} size="sm">
                    {policy.defaultRequirePkce ? 'Required' : 'Not required'}
                  </Text>
                </Group>
              </Stack>
            </Box>
          )}

          {policy?.defaultGrantTypes.includes('authorization_code') && (
            <Checkbox label="Allow refresh tokens" {...form.getInputProps('allowRefreshTokens', { type: 'checkbox' })} />
          )}

          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={draft.modal.onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={mutation.isPending} disabled={!policy}>
              Create application
            </Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}
