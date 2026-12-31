import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { Alert, Button, Group, Pill, Stack, TagsInput, Text, VisuallyHidden } from '@mantine/core';
import { useMutation } from '@tanstack/react-query';
import { useForm } from '@mantine/form';
import { useRef, useState } from 'react';
import { focusInvalidField } from '@/lib/focus-invalid-field';
import type { Application } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { UriList } from '@/components/UriList';
import { api, getApiErrorMessage } from '@/lib/api';

export function EditOAuthModal({ app, onSaved, onClose }: { app: Application; onSaved: () => void; onClose: () => void }) {
  const usesRedirects = app.allowedGrantTypes.includes('authorization_code');
  const fields = useRef<HTMLDivElement>(null);
  const scopeInput = useRef<HTMLInputElement>(null);
  const [removedScope, setRemovedScope] = useState('');
  const form = useForm({ initialValues: {
    redirectUris: app.redirectUris.length ? app.redirectUris : [''],
    postLogoutUris: app.postLogoutRedirectUris.length ? app.postLogoutRedirectUris : [''],
    scopes: app.allowedScopes,
  } });
  const { redirectUris, postLogoutUris, scopes } = form.values;

  const mutation = useMutation({
    mutationFn: () =>
      api.applications.configureApplicationOAuth(app.id, {
        profile: app.profile,
        clientType: app.clientType,
        allowedGrantTypes: app.allowedGrantTypes,
        allowedScopes: scopes,
        redirectUris: redirectUris.map((uri) => uri.trim()).filter(Boolean),
        postLogoutRedirectUris: postLogoutUris.map((uri) => uri.trim()).filter(Boolean),
        requirePkce: app.requirePkce,
        requireConsent: app.requireConsent,
      }),
    onSuccess: () => {
      onSaved();
      onClose();
    },
  });

  const submit = () => {
    if (usesRedirects && redirectUris.every((uri) => !uri.trim())) {
      form.setFieldError('redirectUris', 'At least one redirect URI is required for this profile.');
      focusInvalidField(fields.current);
      return;
    }
    mutation.mutate();
  };

  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard OAuth configuration draft?');
  return (
    <Modal opened {...draft.modal} title="Edit OAuth configuration" centered size="lg">
      <Stack gap="md" ref={fields}>
        <ApprovalFreshness />
        {mutation.isError && (
          <Alert color="red" icon={<Icon name="circle-alert" size={18} />} variant="light">
            {getApiErrorMessage(mutation.error)}
          </Alert>
        )}

        {usesRedirects ? (
          <>
            <UriList
              label="Redirect URIs *"
              values={redirectUris}
              onChange={(values) => form.setFieldValue('redirectUris', values)}
              placeholder="https://app.example.com/callback"
              error={form.errors.redirectUris as string | undefined}
            />
            <UriList
              label="Post-logout redirect URIs"
              values={postLogoutUris}
              onChange={(values) => form.setFieldValue('postLogoutUris', values)}
              placeholder="https://app.example.com/signed-out"
            />
          </>
        ) : (
          <Alert color="blue" icon={<Icon name="server" size={18} />} variant="light">
            This client uses <code style={{ fontFamily: 'var(--mw-mono)' }}>client_credentials</code> and never redirects a user, so it has no redirect URIs.
          </Alert>
        )}

        <TagsInput
          ref={scopeInput}
          label="Allowed scopes"
          description="Press Enter to add a scope."
          placeholder="Add a scope"
          value={scopes}
          onChange={(values) => form.setFieldValue('scopes', values)}
          renderPill={({ value, onRemove }) => (
            <Pill withRemoveButton onRemove={onRemove} h={{ base: 44, sm: 30 }} styles={{ label: { height: 'auto', paddingInlineEnd: 6 } }}
              // Mantine's dialog trap skips even aria-hidden="false". Remove the attribute.
              removeButtonProps={{ tabIndex: 0, 'aria-hidden': undefined, 'aria-label': `Remove scope ${value}` }}>
              {value}
            </Pill>
          )}
          onRemove={value => {
            setRemovedScope(value);
            scopeInput.current?.focus();
          }}
          styles={{ input: { fontFamily: 'var(--mw-mono)' } }}
        />

        <VisuallyHidden role="status">{removedScope && !scopes.includes(removedScope) && `Removed scope ${removedScope}.`}</VisuallyHidden>
        <Text c="dimmed" size="xs">
          Profile, client type, grant types and PKCE stay fixed by the application profile ({app.profile}).
        </Text>

        <Group justify="flex-end" gap="sm" mt="xs">
          <Button variant="default" onClick={draft.modal.onClose}>
            Cancel
          </Button>
          <Button loading={mutation.isPending} onClick={submit}>
            Save configuration
          </Button>
        </Group>
      </Stack>
      {draft.confirmation}
    </Modal>
  );
}
