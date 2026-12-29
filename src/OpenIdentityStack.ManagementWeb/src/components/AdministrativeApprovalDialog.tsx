import { Button, Checkbox, Group, Modal, Stack, Text } from '@mantine/core';
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { ApprovalContext } from './approval-context';
import { setAdministrativeApprovalHandler, type ApiError } from '@/lib/api';

export function AdministrativeApprovalDialog({ children, onReauthenticate }: { children?: ReactNode; onReauthenticate: () => Promise<void> }) {
  const [inline, setInline] = useState(false);
  const [request, setRequest] = useState<ApiError | null>(null);
  const [acknowledged, setAcknowledged] = useState(false);
  const dialogOpen = useRef(false);
  const resolveRequest = useRef<((approved: boolean) => void) | null>(null);

  useEffect(() => {
    setAdministrativeApprovalHandler((error) => new Promise<boolean>((resolve) => {
      if (resolveRequest.current) { resolve(false); return; }
      resolveRequest.current = resolve;
      setAcknowledged(false);
      setInline(dialogOpen.current);
      setRequest(error);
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
    setAcknowledged(false);
  }, []);

  const register = useCallback(() => {
    dialogOpen.current = true;
    return () => {
      dialogOpen.current = false;
      if (resolveRequest.current) close(false);
    };
  }, [close]);

  const requiresAuthentication = request?.errorCode === 'Forbidden.AdministrativeApproval.ReauthenticationRequired';
  const controls = useMemo(
    () =>
      request && (
        <Stack mt={inline ? 'md' : 0} role="group" aria-label="Administrative approval">
          {inline && <Text fw={600}>Approve administrative operation</Text>}
          {requiresAuthentication ? (
            <Text>Sign in again, then repeat this operation within five minutes.</Text>
          ) : (
            <Checkbox data-autofocus autoFocus={inline} checked={acknowledged} onChange={(event) => setAcknowledged(event.currentTarget.checked)}
              label="I acknowledge the effects of this operation." />
          )}
          <Group justify="flex-end">
            <Button data-autofocus={requiresAuthentication || undefined} autoFocus={inline && requiresAuthentication} variant="default" onClick={() => close(false)}>Cancel</Button>
            {requiresAuthentication ? (
              <Button onClick={() => { close(false); void onReauthenticate(); }}>Sign in again</Button>
            ) : (
              <Button disabled={!acknowledged} onClick={() => close(true)}>Approve operation</Button>
            )}
          </Group>
        </Stack>
      ),
    [acknowledged, close, inline, onReauthenticate, request, requiresAuthentication]
  );

  const contextValue = useMemo(
    () => ({ register, controls: inline ? controls : null }),
    [register, inline, controls]
  );

  return (
    <ApprovalContext.Provider value={contextValue}>
      {children}
      <Modal opened={!!request && !inline} onClose={() => close(false)} title="Approve administrative operation" centered>
        {!inline && controls}
      </Modal>
    </ApprovalContext.Provider>
  );
}
