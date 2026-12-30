import { Button, Checkbox, Group, Modal, Stack, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { ApprovalContext, useApprovalWindow } from './approval-context';
import { formatDateTime } from '@/lib/format';
import { api, setAdministrativeApprovalHandler } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { rolesRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { PermissionList } from '@/features/roles/PermissionList';
import type { ApprovalSummary } from '@openidentitystack/admin-api-client';

type ApprovalRequest = { requiresAuthentication: boolean; summary?: ApprovalSummary };

export function AdministrativeApprovalDialog({ children, onReauthenticate, authenticatedAt }: {
  children?: ReactNode;
  onReauthenticate: (requestId?: string) => Promise<void>;
  authenticatedAt?: number;
}) {
  const [inline, setInline] = useState(false);
  const [request, setRequest] = useState<ApprovalRequest | null>(null);
  const dialogOpen = useRef(false);
  const resolveRequest = useRef<((approved: boolean) => void) | null>(null);

  useEffect(() => {
    setAdministrativeApprovalHandler((error, summary) => new Promise<boolean>((resolve) => {
      if (resolveRequest.current) { resolve(false); return; }
      resolveRequest.current = resolve;
      setInline(dialogOpen.current);
      setRequest({ requiresAuthentication: error.errorCode === 'Forbidden.AdministrativeApproval.ReauthenticationRequired', summary });
    }));
    return () => {
      setAdministrativeApprovalHandler(null);
      resolveRequest.current?.(false);
      resolveRequest.current = null;
    };
  }, []);

  const close = useCallback((approved: boolean) => {
    resolveRequest.current?.(approved);
    resolveRequest.current = null;
    setRequest(null);
  }, []);

  const register = useCallback(() => {
    dialogOpen.current = true;
    return () => {
      dialogOpen.current = false;
      if (resolveRequest.current) close(false);
    };
  }, [close]);

  const title = request?.summary?.action ?? 'Review administrative change';
  const reviewingRequest = request?.summary?.accessRequest?.id;
  const controls = useMemo(() => request && <ApprovalControls request={request} inline={inline} title={title}
    close={close} reauthenticate={async () => {
      const current = resolveRequest.current;
      await onReauthenticate(reviewingRequest);
      if (resolveRequest.current === current) close(false);
    }} />, [close, inline, onReauthenticate, request, reviewingRequest, title]);

  const contextValue = useMemo(
    () => ({ register, controls: inline ? controls : null, reviewingRequest, authenticatedAt, reauthenticate: onReauthenticate }),
    [register, inline, controls, reviewingRequest, authenticatedAt, onReauthenticate]
  );

  return (
    <ApprovalContext.Provider value={contextValue}>
      {children}
      <Modal opened={!!request && !inline} onClose={() => close(false)} title={title} centered>
        {!inline && controls}
      </Modal>
    </ApprovalContext.Provider>
  );
}

function ApprovalControls({ request, inline, title, close, reauthenticate }: {
  request: ApprovalRequest; inline: boolean; title: string; close: (approved: boolean) => void; reauthenticate: () => Promise<void>;
}) {
  const { approval, timeLeft, deadline } = useApprovalWindow();
  const access = request.summary?.accessRequest;
  const expired = !!access && approval?.authenticatedAt != null && !timeLeft;
  const requiresAuthentication = request.requiresAuthentication || expired;
  const [signIn, setSignIn] = useState<'idle' | 'pending' | 'failed'>('idle');
  const resume = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (expired && document.activeElement === document.body) resume.current?.focus();
  }, [expired]);
  const [acknowledged, setAcknowledged] = useState<boolean | string[]>(false);
  const { evidence, permissions } = usePermissionReview(access);
  const confirmed = !!evidence && acknowledged === evidence;

  return <Stack mt={inline ? 'md' : 0} role="group" aria-label={title} style={{ overflowWrap: 'anywhere' }}>
    {inline && <Text fw={600}>{title}</Text>}
    {request.summary && <ApprovalDetails summary={request.summary} inline={inline} requiresAuthentication={requiresAuthentication}
      timeLeft={timeLeft} deadline={deadline}>{permissions}</ApprovalDetails>}
    <ApprovalAcknowledgement summary={request.summary} inline={inline} requiresAuthentication={requiresAuthentication}
      confirmed={confirmed} disabled={!evidence} onChange={checked => setAcknowledged(checked && evidence)} />
    {signIn === 'failed' && <Text role="alert" c="red">Could not start sign-in. Your edits are still here. Try again.</Text>}
    <Group justify="flex-end">
      <Button data-autofocus={(!access && requiresAuthentication) || undefined} autoFocus={inline && requiresAuthentication} variant="default" onClick={() => close(false)}>Cancel</Button>
      {requiresAuthentication ? (
        <Button ref={resume} loading={signIn === 'pending'} onClick={async () => {
          setSignIn('pending');
          try { await reauthenticate(); }
          catch { setSignIn('failed'); }
        }}>Sign in again</Button>
      ) : request.summary && (
        <Button disabled={!confirmed} onClick={() => close(true)}>{request.summary.action}</Button>
      )}
    </Group>
  </Stack>;
}

function usePermissionReview(access: ApprovalSummary['accessRequest']) {
  const canRead = hasPermission(useAuth().permissions, rolesRead);
  const roleId = access?.roleId;
  const inspect = !!roleId && canRead;
  const role = useQuery({
    queryKey: ['role', roleId], queryFn: () => api.roles.getRole(roleId!), enabled: inspect, refetchOnMount: 'always',
  });
  const ready = role.isSuccess && role.fetchStatus === 'idle' && role.data?.id === roleId && Array.isArray(role.data?.permissions);
  // A grant must be acknowledged against the permission list the reviewer actually saw.
  const evidence = inspect && access.decision !== 'deny' ? ready && role.data.permissions : true;
  const permissions = inspect && <Stack gap={4}>
    <Text size="sm" fw={600}>Requested permissions</Text>
    {ready ? <PermissionList permissions={role.data.permissions} />
      : role.isFetching ? <Text size="sm" role="status">Loading permissions…</Text>
      : <Group gap="xs">
        <Text size="sm" role="alert">Permissions unavailable.</Text>
        <Button variant="default" onClick={() => void role.refetch()}>Retry</Button>
      </Group>}
  </Stack>;
  return { evidence, permissions };
}

function ApprovalAcknowledgement({ summary, inline, requiresAuthentication, confirmed, disabled, onChange }: {
  summary?: ApprovalSummary; inline: boolean; requiresAuthentication: boolean;
  confirmed: boolean; disabled: boolean; onChange: (checked: boolean) => void;
}) {
  const access = summary?.accessRequest;
  if (requiresAuthentication) {
    return <Text role={access ? 'alert' : undefined}>{access ? 'Approval sign-in expired. Sign in again to review this request. No decision was saved.'
      : 'Signing in again discards unsaved input. Return to this section, review the change and submit it again within five minutes.'}</Text>;
  }
  if (!summary) return <Text role="alert">Cannot verify which change needs approval. Cancel and retry.</Text>;
  return <Checkbox data-autofocus={access ? undefined : true} autoFocus={inline} disabled={disabled} checked={confirmed}
    onChange={(event) => onChange(event.currentTarget.checked)}
    label={access ? `I understand that ${access.consequence}` : 'I acknowledge the effects of this operation.'} />;
}

function ApprovalDetails({ summary, inline, requiresAuthentication, timeLeft, deadline, children }: {
  summary: ApprovalSummary; inline: boolean; requiresAuthentication: boolean;
  timeLeft: string | null; deadline: number; children: ReactNode;
}) {
  const access = summary.accessRequest;
  return <>
    <Text size="sm" style={{ whiteSpace: 'pre-wrap', textWrap: 'pretty', outlineOffset: 0 }}
      data-autofocus={access && !inline ? true : undefined} tabIndex={access ? -1 : undefined}>{summary.effect}</Text>
    {access && <>
      <Text size="sm"><Text span fw={600} inherit>Reason</Text>{' '}<bdi>{access.justification || 'No reason provided.'}</bdi></Text>
      {children}
      {requiresAuthentication ? <Text size="sm" fw={600}>If you confirm, {access.consequence}</Text>
        : timeLeft && <Text size="sm" role="status">Approval sign-in · {timeLeft}. Expires {formatDateTime(deadline)}.</Text>}
    </>}
  </>;
}
