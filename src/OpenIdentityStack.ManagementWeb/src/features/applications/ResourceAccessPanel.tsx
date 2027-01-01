import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { ConfirmModal } from '@/components/ConfirmModal';
import { Alert, Button, Checkbox, Group, Select, Stack, Text, TextInput, Textarea } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useMutation, useQuery, useQueryClient, type UseQueryResult } from '@tanstack/react-query';
import { useState } from 'react';
import type { ClientResourceGrant, ProtectedResource, ResourceConfiguration } from '@openidentitystack/admin-api-client';
import { SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { UnsavedChanges } from '@/components/UnsavedChanges';

const lines = (value: string) => [...new Set(value.split(/[\n,]/).map((item) => item.trim()).filter(Boolean))];

type ResourceAccessProps = { applicationId: string; clientId: string; canWrite: boolean; onExplore?: (id: string) => void };

export function ResourceAccessPanel(props: ResourceAccessProps) {
  return <ResourceAccessPanelForApplication key={props.applicationId} {...props} />;
}

function ResourceAccessPanelForApplication({ applicationId, clientId, canWrite, onExplore }: ResourceAccessProps) {
  const queryClient = useQueryClient();
  const resources = useQuery({ queryKey: ['protected-resources'], queryFn: () => api.applications.listProtectedResources() });
  const grants = useQuery({ queryKey: ['application', applicationId, 'resource-grants'], queryFn: () => api.applications.listClientResourceGrants(applicationId) });
  const [selected, setSelected] = useState<string | null>(null);
  const [nextResource, setNextResource] = useState<string | null>(null);
  const [editing, setEditing] = useState<ProtectedResource | 'new' | null>(null);
  const [delegated, setDelegated] = useState('');
  const [machine, setMachine] = useState('');
  const [baseline, setBaseline] = useState<ClientResourceGrant>();
  const expectedRevision = baseline?.revision;
  const dirty = grantChanged(delegated, machine, baseline);
  const [confirmRevoke, setConfirmRevoke] = useState(false);
  const resource = resources.data?.find((item) => item.id === selected);
  const save = useMutation({
    mutationFn: () => api.applications.configureClientResourceGrant(applicationId, selected!, {
      delegatedPermissions: lines(delegated), applicationPermissions: lines(machine), expectedRevision,
    }),
    onSuccess: (saved) => {
      setBaseline(saved);
      void queryClient.invalidateQueries({ queryKey: ['application', applicationId, 'resource-grants'] });
    },
  });
  const revoke = useMutation({
    mutationFn: () => api.applications.revokeClientResourceGrant(applicationId, selected!, expectedRevision!),
    onSuccess: () => {
      setDelegated('');
      setMachine('');
      setBaseline(undefined);
      setConfirmRevoke(false);
      void queryClient.invalidateQueries({ queryKey: ['application', applicationId, 'resource-grants'] });
    },
  });
  const choose = (id: string | null) => {
    setNextResource(null);
    setSelected(id);
    const existing = grants.data?.find((item) => item.resourceId === id);
    setDelegated(existing?.delegatedPermissions.join('\n') ?? '');
    setMachine(existing?.applicationPermissions.join('\n') ?? '');
    setBaseline(existing);
    setConfirmRevoke(false);
    save.reset();
    revoke.reset();
  };
  const failed = resources.error ?? grants.error ?? save.error ?? revoke.error;
  return <SectionCard title="Resource access">
    <Stack>
      {canWrite && dirty && <UnsavedChanges subject="resource grant" />}
      <Text size="sm">A resource defines a token audience and permission namespaces. Delegated ceilings limit user permissions; application permissions authorize machine tokens. OAuth scopes alone grant no permissions.</Text>
      {failed && <Alert color="red">{getApiErrorMessage(failed)}</Alert>}
      <ResourcePicker resources={resources} canWrite={canWrite} onAdd={() => setEditing('new')} selected={selected}
        onChange={(id) => dirty ? setNextResource(id) : choose(id)}
        disabled={grants.isPending || save.isPending || revoke.isPending} />
      <ConfirmModal opened={nextResource !== null} title="Discard unsaved changes?"
        message={`Switching resources will discard your changes to the grant for ${resource?.displayName}.`}
        confirmLabel="Discard changes" onConfirm={() => choose(nextResource)} onClose={() => setNextResource(null)} />
      {resource && onExplore && <Button variant="light" onClick={() => onExplore(resource.id)}>View effective access across applications</Button>}
      {resource && <SelectedResourceGrant
        resource={resource}
        canWrite={canWrite}
        delegated={delegated}
        machine={machine}
        canRevoke={expectedRevision !== undefined}
        savePending={save.isPending}
        dirty={dirty}
        saveSucceeded={save.isSuccess}
        onDelegatedChange={setDelegated}
        onMachineChange={setMachine}
        onEdit={() => setEditing(resource)}
        onSave={() => save.mutate()}
        onRevoke={() => setConfirmRevoke(true)}
      />}
      {editing && <ResourceEditor key={editing === 'new' ? 'new' : editing.id} resource={editing === 'new' ? null : editing} close={() => setEditing(null)} />}
      {canWrite && resource && <ConfirmModal opened={confirmRevoke} title="Revoke resource grant"
        message={`Revoke access to ${resource.displayName} (${resource.audience}) for client ${clientId}? Future token requests from this client for this resource will be rejected.`}
        confirmLabel="Confirm revocation" loading={revoke.isPending} onConfirm={() => revoke.mutate()} onClose={() => setConfirmRevoke(false)} />}
    </Stack>
  </SectionCard>;
}

function grantChanged(delegated: string, machine: string, baseline?: ClientResourceGrant) {
  return lines(delegated).join('\n') !== (baseline?.delegatedPermissions.join('\n') ?? '') ||
    lines(machine).join('\n') !== (baseline?.applicationPermissions.join('\n') ?? '');
}

function ResourcePicker({ resources, canWrite, onAdd, selected, onChange, disabled }: {
  resources: UseQueryResult<ProtectedResource[]>; canWrite: boolean; onAdd: () => void;
  selected: string | null; onChange: (id: string | null) => void; disabled: boolean;
}) {
  return <>
    {resources.isSuccess && !resources.data.length && <Text role="status" size="sm">
      No protected resources yet. {canWrite ? 'Add one to configure permissions for this application.'
        : 'Ask an application administrator to add one.'}
    </Text>}
    {canWrite && <Button variant="light" onClick={onAdd}>Add protected resource</Button>}
    {(resources.isPending || !!resources.data?.length) && <Select label="Protected resource" placeholder="Choose a resource" value={selected} allowDeselect={false}
      onChange={onChange} disabled={resources.isPending || disabled}
      data={(resources.data ?? []).map(item => ({ value: item.id, label: `${item.displayName} — ${item.audience} — ${item.scope}` }))} />}
  </>;
}

function ResourceEditor({ resource, close }: { resource: ProtectedResource | null; close: () => void }) {
  const queryClient = useQueryClient();
  const form = useForm({ initialValues: {
    displayName: resource?.displayName ?? '',
    audience: resource?.audience ?? '',
    scope: resource?.scope ?? '',
    namespaces: resource?.permissionNamespaces.join('\n') ?? '',
    enabled: resource?.enabled ?? true,
  } });
  const save = useMutation({
    mutationFn: () => {
      const { namespaces, ...fields } = form.values;
      const data: ResourceConfiguration = { ...fields, permissionNamespaces: lines(namespaces), expectedRevision: resource?.revision };
      return resource ? api.applications.configureProtectedResource(resource.id, data) : api.applications.createProtectedResource(data);
    },
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: ['protected-resources'] }); close(); },
  });
  const draft = useDraftDismissal(form.isDirty(), close, 'Discard protected resource draft?');
  return <Modal opened {...draft.modal} title={resource ? 'Edit protected resource' : 'Add protected resource'}
    closeOnEscape={!save.isPending && draft.modal.closeOnEscape} withCloseButton={!save.isPending} closeOnClickOutside={!save.isPending}>
    <form onSubmit={(event) => { event.preventDefault(); save.mutate(); }}><Stack>
      {save.error && <Alert color="red">{getApiErrorMessage(save.error)}</Alert>}
      <TextInput label="Display name" required {...form.getInputProps('displayName')} />
      <TextInput label="Audience URI" description="An HTTPS URL or URN. Immutable after creation." required readOnly={!!resource} {...form.getInputProps('audience')} />
      <TextInput label="Resource scope" required readOnly={!!resource} {...form.getInputProps('scope')} />
      <Textarea label="Permission namespaces" description="Existing registered application identifiers, one per line." required {...form.getInputProps('namespaces')} />
      <Checkbox label="Enabled" {...form.getInputProps('enabled', { type: 'checkbox' })} />
      <Group justify="flex-end"><Button variant="default" disabled={save.isPending} onClick={draft.modal.onClose}>Cancel</Button><Button type="submit" loading={save.isPending}>Save resource</Button></Group>
    </Stack></form>
    {draft.confirmation}
  </Modal>;
}

function SelectedResourceGrant({
  resource,
  canWrite,
  delegated,
  machine,
  canRevoke,
  savePending,
  dirty,
  saveSucceeded,
  onDelegatedChange,
  onMachineChange,
  onEdit,
  onSave,
  onRevoke,
}: {
  resource: ProtectedResource;
  canWrite: boolean;
  delegated: string;
  machine: string;
  canRevoke: boolean;
  savePending: boolean;
  dirty: boolean;
  saveSucceeded: boolean;
  onDelegatedChange: (value: string) => void;
  onMachineChange: (value: string) => void;
  onEdit: () => void;
  onSave: () => void;
  onRevoke: () => void;
}) {
  return <>
    <Text size="sm">Audience: {resource.audience}</Text>
    <Text size="sm">Request scope: {resource.scope}. Namespaces: {resource.permissionNamespaces.join(', ')}</Text>
    {!resource.enabled && <Alert color="yellow">This resource is disabled. Token requests will be rejected.</Alert>}
    {resource.isAdministrative ? <Alert>Administrative access requires its dedicated approval workflow.</Alert> : <>
      {canWrite && <Button variant="subtle" onClick={onEdit}>Edit resource mapping</Button>}
      <Textarea label="Delegated permission ceiling" description="One permission or terminal wildcard per line. An empty ceiling withdraws delegated token approval." value={delegated} onChange={(event) => onDelegatedChange(event.currentTarget.value)} readOnly={!canWrite} minRows={3} />
      <Textarea label="Application permissions" description="Explicit permissions for client credentials. An empty list withdraws client-credentials token approval." value={machine} onChange={(event) => onMachineChange(event.currentTarget.value)} readOnly={!canWrite} minRows={3} />
      {canWrite && <Button onClick={onSave} loading={savePending}>Save resource grant</Button>}
      {canWrite && canRevoke && <Button color="red" variant="light" onClick={onRevoke}>Revoke resource grant</Button>}
      {dirty ? <Text role="status">Unsaved changes</Text> : saveSucceeded && <Text role="status">Resource grant saved.</Text>}
    </>}
  </>;
}
