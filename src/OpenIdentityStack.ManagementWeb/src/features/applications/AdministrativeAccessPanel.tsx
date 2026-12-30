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
  const added = current.filter(key => !previous.includes(key));
  const removed = previous.filter(key => !current.includes(key));
  return [
    ...(added.length ? [`${label} added · ${added.join(', ')}`] : []),
    ...(removed.length ? [`${label} removed · ${removed.join(', ')}`] : []),
  ];
}

function AdministrativeAccessForm({ applicationId, canWrite, canReadCatalog, access, onSaved }: PanelProps & {
  access: AdministrativeAccess; onSaved: (result: AdministrativeAccess) => void;
}) {
  const [delegated, setDelegated] = useState(() => access.delegatedPermissions.join('\n'));
  const [machine, setMachine] = useState(() => access.applicationPermissions.join('\n'));
  const { approval, timeLeft, expiring } = useApprovalWindow(canWrite);
  const stale = !!approval && !timeLeft;
  const signInFirst = canWrite && !access.approved && stale;
  const canEdit = canWrite && !signInFirst;
  const catalog = useQuery({
    queryKey: ['permission-catalog'],
    queryFn: () => api.roles.getPlatformPermissionCatalog(),
    enabled: canEdit && !!canReadCatalog,
  });
  const options = canEdit && canReadCatalog ? catalog.data?.items.filter(item => item.assignable).map(item => item.permission) : undefined;
  const delegatedPermissions = parsePermissions(delegated);
  const applicationPermissions = parsePermissions(machine);
  const dirty = permissionsChanged(delegatedPermissions, access.delegatedPermissions)
    || permissionsChanged(applicationPermissions, access.applicationPermissions);
  const withdraw = access.approved && !delegatedPermissions.length && !applicationPermissions.length;
  const action = !access.approved ? 'Request administrative approval'
    : withdraw ? 'Withdraw administrative access' : 'Save administrative access';
  const delegatedError = validatePermissions(delegatedPermissions, options);
  const machineError = validatePermissions(applicationPermissions, options);
  const increase = access.approved ? [
    !delegatedError && expands(access.delegatedPermissions, delegatedPermissions) && 'Delegated',
    !machineError && expands(access.applicationPermissions, applicationPermissions) && 'Machine',
  ].filter(Boolean).join(' and ') : '';
  const save = useMutation({
    mutationFn: () => api.administrativeAccess.save(applicationId, {
      delegatedPermissions, applicationPermissions, expectedRevision: access.revision,
    }),
    onSuccess: onSaved,
  });
  return <Stack>
    {canWrite && dirty && <UnsavedChanges subject="Admin API grant" />}
    <Text fw={600}>{access.approved ? 'Approved' : 'Not approved'}</Text>
    {canWrite && approval && <div className="mw-approval-window">
      <ApprovalFreshness readOnly={signInFirst} notice={<>
        <span role="status">{approvalMessage(signInFirst, dirty, increase, stale)}</span>
        {timeLeft && <span role="timer" style={{ fontVariantNumeric: 'tabular-nums' }}> · {timeLeft}</span>}
        {expiring && '. Sign in again for five minutes.'}
      </>} />
    </div>}
    <Text size="sm">New or increased access requires a human administrator with the explicit all-permissions grant. Approve within five minutes of signing in.</Text>
    <Text size="sm">{canEdit ? 'Separate permission keys with commas or new lines.' : 'Read-only access.'}
      {canEdit && access.approved && ' Clear both ceilings to withdraw access.'}
      {' '}* includes every current and future permission.</Text>
    {canEdit && canReadCatalog && catalog.isError && <ErrorState title="Could not load permission suggestions"
      message="You can still paste keys. The server will check them when you save." onRetry={() => void catalog.refetch()} />}
    <Ceiling name="Delegated" description="Users also need these permissions on their own accounts."
      value={delegated} onChange={setDelegated} error={delegatedError} options={options} readOnly={!canEdit} disabled={save.isPending} />
    <Ceiling name="Machine" description="Clients use these permissions without a signed-in user."
      value={machine} onChange={setMachine} error={machineError} options={options} readOnly={!canEdit} disabled={save.isPending} />
    {save.isError && <Alert color="red" role="alert">{getApiErrorMessage(save.error)}</Alert>}
    {canEdit && <Button onClick={() => save.mutate()} color={withdraw ? 'red' : undefined}
      disabled={!dirty || !!delegatedError || !!machineError || catalog.isLoading || (!!increase && stale)}
      loading={save.isPending} styles={{ root: { height: 'auto', minHeight: 36 }, label: { whiteSpace: 'normal' } }}>{action}</Button>}
  </Stack>;
}

function Ceiling({ name, description, value, onChange, error, options, disabled, readOnly }: {
  name: string; description: string; value: string; onChange: (value: string) => void;
  error?: string; options?: string[]; disabled: boolean; readOnly: boolean;
}) {
  const selected = parsePermissions(value);
  return <Stack gap="xs">
    <Textarea label={`${name} permission ceiling`} description={description} value={value}
      onChange={event => onChange(event.currentTarget.value)} error={readOnly ? undefined : error}
      readOnly={readOnly} placeholder={readOnly ? 'No permissions' : undefined} disabled={disabled} autosize minRows={readOnly ? 1 : 3} />
    {options && <Select searchable value={null} disabled={disabled} aria-label={`Add a ${name.toLowerCase()} permission`}
      placeholder={`Add a ${name.toLowerCase()} permission`} data={options.filter(key => !selected.includes(key))}
      nothingFoundMessage="No matching permissions" onChange={key => key && onChange([...selected, key].join('\n'))} />}
  </Stack>;
}

function parsePermissions(value: string) {
  return [...new Set(value.split(/[\n,]/).map(permission => permission.trim().toLowerCase()).filter(Boolean))];
}

function expands(saved: string[], keys: string[]) {
  return !saved.includes(allPermissions) && !hasEveryPermission(saved, keys);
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

function permissionsChanged(keys: string[], saved: string[]) {
  return keys.length !== saved.length || saved.some(key => !keys.includes(key.toLowerCase()));
}

function validatePermissions(keys: string[], options?: string[]) {
  if (keys.length > 500) return 'Enter up to 500 permissions.';
  const invalid = keys.find(key => options ? !options.includes(key) : !/^(?:\*|[a-z-]+:(?:[a-z-]+|\*))$/.test(key));
  if (invalid) return `Check “${invalid}”. Enter a platform permission such as users:read.`;
}
