import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { useApprovalWindow } from '@/components/approval-context';
import { FieldPlaceholder } from '@/components/Loading';
import { Alert, Button, Select, Stack, Text, Textarea } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { api, getApiErrorMessage } from '@/lib/api';
import { allPermissions, hasEveryPermission } from '@/lib/permissions';
import { ErrorState, SectionCard } from '@/components/primitives';
import { UnsavedChanges } from '@/components/UnsavedChanges';
import type { AdministrativeAccess } from '@openidentitystack/admin-api-client';

type PanelProps = { applicationId: string; clientId?: string; canWrite: boolean; canReadCatalog?: boolean };

export function AdministrativeAccessPanel({ applicationId, clientId = applicationId, canWrite, canReadCatalog }: PanelProps) {
  const queryClient = useQueryClient();
  const [receipt, setReceipt] = useState<{ applicationId: string; revision: number | null; changes: string[] }>();
  const query = useQuery({ queryKey: ['application', applicationId, 'administrative-access'], queryFn: () => api.administrativeAccess.get(applicationId) });
  const confirmation = useRef<HTMLParagraphElement>(null);
  useEffect(() => {
    if (receipt) confirmation.current?.focus();
  }, [receipt, query.data?.revision]);
  if (query.isPending) return <SectionCard title="Administrative access">
    <Stack aria-busy><FieldPlaceholder height={84} /><FieldPlaceholder height={84} /></Stack>
  </SectionCard>;
  if (query.isError) return <ErrorState title="Could not load administrative access"
    message={getApiErrorMessage(query.error)} onRetry={() => void query.refetch()} />;
  const access = query.data;
  const onSaved = (result: AdministrativeAccess) => {
    const changes = [
      ...describeChanges('Delegated', access.delegatedPermissions, result.delegatedPermissions),
      ...describeChanges('Machine', access.applicationPermissions, result.applicationPermissions),
    ];
    setReceipt({ applicationId, revision: result.revision, changes });
    queryClient.setQueryData(['application', applicationId, 'administrative-access'], result);
  };
  return <SectionCard title="Administrative access" description="Administrative tokens target only the Admin API. Request a separate token for business resources.">
    <div role="status" aria-atomic="true" style={{ overflowWrap: 'anywhere' }}>
      {receipt?.applicationId === applicationId && receipt.revision === access.revision && (
        <Stack gap={4} mb="sm">
          <Text ref={confirmation} tabIndex={-1} fw={600}>Administrative access {access.approved ? 'saved' : 'withdrawn'} for <bdi>{clientId}</bdi> · Revision {access.revision}</Text>
          {receipt.changes.map(change => <Text key={change} size="sm">{change}</Text>)}
        </Stack>
      )}
    </div>
    <AdministrativeAccessForm key={access.revision ?? 'unapproved'} applicationId={applicationId}
      canWrite={canWrite} canReadCatalog={canReadCatalog} access={access} onSaved={onSaved} />
  </SectionCard>;
}

function describeChanges(label: string, previous: string[], current: string[]) {
  const before = new Set(previous);
  const after = new Set(current);
  const added = current.filter(key => !before.has(key));
  const removed = previous.filter(key => !after.has(key));
  return [
    ...(added.length ? [`${label} added · ${added.join(', ')}`] : []),
    ...(removed.length ? [`${label} removed · ${removed.join(', ')}`] : []),
  ];
}

function useCeiling(saved: string[], options?: Set<string>) {
  const [value, onChange] = useState(() => saved.join('\n'));
  const selected = new Set(value.split(/[\n,]/).map(permission => permission.trim().toLowerCase()).filter(Boolean));
  const keys = [...selected];
  const error = validatePermissions(keys, options);
  const dirty = selected.size !== saved.length || saved.some(key => !selected.has(key.toLowerCase()));
  const increased = !error && !saved.includes(allPermissions) && !hasEveryPermission(saved, keys);
  return { value, onChange, selected, keys, error, dirty, increased };
}

function useAccessDraft(access: AdministrativeAccess, options: Set<string> | undefined, stale: boolean) {
  const delegated = useCeiling(access.delegatedPermissions, options);
  const machine = useCeiling(access.applicationPermissions, options);
  const dirty = delegated.dirty || machine.dirty;
  const withdraw = access.approved && !delegated.keys.length && !machine.keys.length;
  const action = !access.approved ? 'Request administrative approval'
    : withdraw ? 'Withdraw administrative access' : 'Save administrative access';
  const increase = access.approved ? [
    delegated.increased && 'Delegated',
    machine.increased && 'Machine',
  ].filter(Boolean).join(' and ') : '';
  const canSave = dirty && !delegated.error && !machine.error && !(increase && stale);
  return { delegated, machine, dirty, withdraw, action, increase, canSave };
}

function useAccessEditor(approved: boolean, canWrite: boolean, canReadCatalog?: boolean) {
  const { approval, timeLeft, expiring } = useApprovalWindow(canWrite);
  const stale = !!approval && !timeLeft;
  const signInFirst = canWrite && !approved && stale;
  const canEdit = canWrite && !signInFirst;
  const suggest = canEdit && !!canReadCatalog;
  const catalog = useQuery({
    queryKey: ['permission-catalog'],
    queryFn: () => api.roles.getPlatformPermissionCatalog(),
    enabled: suggest,
  });
  const options = suggest && catalog.data ? new Set(catalog.data.items.filter(item => item.assignable).map(item => item.permission)) : undefined;
  return { showNotice: canWrite && !!approval, timeLeft, expiring, stale, signInFirst, canEdit, suggest, catalog, options };
}

function AdministrativeAccessForm({ applicationId, canWrite, canReadCatalog, access, onSaved }: PanelProps & {
  access: AdministrativeAccess; onSaved: (result: AdministrativeAccess) => void;
}) {
  const editor = useAccessEditor(access.approved, canWrite, canReadCatalog);
  const { canEdit, catalog, options } = editor;
  const { delegated, machine, dirty, withdraw, action, increase, canSave } = useAccessDraft(access, options, editor.stale);
  const save = useMutation({
    mutationFn: () => api.administrativeAccess.save(applicationId, {
      delegatedPermissions: delegated.keys, applicationPermissions: machine.keys, expectedRevision: access.revision,
    }),
    onSuccess: onSaved,
  });
  return <Stack>
    {canWrite && dirty && <UnsavedChanges subject="Admin API grant" />}
    <AccessGuidance editor={editor} approved={access.approved} dirty={dirty} increase={increase} />
    <Ceiling name="Delegated" description="Users also need these permissions on their own accounts."
      ceiling={delegated} options={options} readOnly={!canEdit} disabled={save.isPending} />
    <Ceiling name="Machine" description="Clients use these permissions without a signed-in user."
      ceiling={machine} options={options} readOnly={!canEdit} disabled={save.isPending} />
    {save.isError && <Alert color="red" role="alert">{getApiErrorMessage(save.error)}</Alert>}
    {canEdit && <Button onClick={() => save.mutate()} color={withdraw ? 'red' : undefined}
      disabled={!canSave || catalog.isLoading}
      loading={save.isPending} styles={{ root: { height: 'auto', minHeight: 36 }, label: { whiteSpace: 'normal' } }}>{action}</Button>}
  </Stack>;
}

function AccessGuidance({ editor, approved, dirty, increase }: {
  editor: ReturnType<typeof useAccessEditor>; approved: boolean; dirty: boolean; increase: string;
}) {
  const { showNotice, signInFirst, stale, timeLeft, expiring, canEdit, suggest, catalog } = editor;
  return <>
    <Text fw={600}>{approved ? 'Approved' : 'Not approved'}</Text>
    {showNotice && <div className="mw-approval-window">
      <ApprovalFreshness readOnly={signInFirst} notice={<>
        <span role="status">{approvalMessage(signInFirst, dirty, increase, stale)}</span>
        {timeLeft && <span role="timer" style={{ fontVariantNumeric: 'tabular-nums' }}> · {timeLeft}</span>}
        {expiring && '. Sign in again for five minutes.'}
      </>} />
    </div>}
    <Text size="sm">New or increased access requires a human administrator with the explicit all-permissions grant. Approve within five minutes of signing in.</Text>
    <Text size="sm">{canEdit ? 'Separate permission keys with commas or new lines.' : 'Read-only access.'}
      {canEdit && approved && ' Clear both ceilings to withdraw access.'}
      {' '}* includes every current and future permission.</Text>
    {suggest && catalog.isError && <ErrorState title="Could not load permission suggestions"
      message="You can still paste keys. The server will check them when you save." onRetry={() => void catalog.refetch()} />}
  </>;
}

function Ceiling({ name, description, ceiling, options, disabled, readOnly }: {
  name: string; description: string; ceiling: ReturnType<typeof useCeiling>;
  options?: Set<string>; disabled: boolean; readOnly: boolean;
}) {
  const { value, onChange, error, selected } = ceiling;
  return <Stack gap="xs">
    <Textarea label={`${name} permission ceiling`} description={description} value={value}
      onChange={event => onChange(event.currentTarget.value)} error={readOnly ? undefined : error}
      readOnly={readOnly} placeholder={readOnly ? 'No permissions' : undefined} disabled={disabled} autosize minRows={readOnly ? 1 : 3} />
    {options && <Select searchable value={null} disabled={disabled} aria-label={`Add a ${name.toLowerCase()} permission`}
      placeholder={`Add a ${name.toLowerCase()} permission`} data={[...options].filter(key => !selected.has(key))}
      nothingFoundMessage="No matching permissions" onChange={key => key && onChange([...selected, key].join('\n'))} />}
  </Stack>;
}

function approvalMessage(signInFirst: boolean, dirty: boolean, increase: string, stale: boolean) {
  if (signInFirst) return dirty
    ? 'Approval sign-in expired. You can review your draft below. Signing in again clears it.'
    : 'Sign in before entering permissions. You’ll have five minutes to request administrative approval.';
  if (increase) return stale
    ? `Sign in again to increase ${increase} access. Signing in clears edits.`
    : `${increase} access increases. Approval required`;
  return stale ? 'You can reduce access now. Sign in before increasing it.' : 'Approval sign-in';
}

function validatePermissions(keys: string[], options?: Set<string>) {
  if (keys.length > 500) return 'Enter up to 500 permissions.';
  const invalid = keys.find(key => options ? !options.has(key) : !/^(?:\*|[a-z-]+:(?:[a-z-]+|\*))$/.test(key));
  if (invalid) return `Check “${invalid}”. Enter a platform permission such as users:read.`;
}
