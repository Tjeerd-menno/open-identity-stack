import { Button, Group, Stack, Text } from '@mantine/core';
import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { useApprovalWindow } from './approval-context';
import { formatDateTime } from '@/lib/format';

export function ApprovalFreshness({ review = false, grant = false, requestId, notice, readOnly }: {
  review?: boolean; grant?: boolean; requestId?: string; notice?: ReactNode; readOnly?: boolean;
}) {
  const { approval, deadline, timeLeft } = useApprovalWindow();
  const signIn = useRef<HTMLButtonElement>(null);
  const message = useRef<HTMLParagraphElement>(null);
  const messageId = useId();
  const [confirm, setConfirm] = useState(false);
  const [pending, setPending] = useState(false);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    if (grant && (!timeLeft || confirm)) signIn.current?.scrollIntoView({ block: 'nearest' });
  }, [grant, confirm, timeLeft]);
  useEffect(() => {
    if (confirm) message.current?.scrollIntoView?.({ block: 'center' });
  }, [confirm]);
  if (!approval) return null;

  return <Stack gap={4}>
    <Group gap="xs">
      <Text ref={message} id={messageId}
        size="sm" fw={timeLeft && !confirm ? 400 : 600} style={{ flex: '1 1 14rem' }}>
        {confirm && grant ? 'Signing in clears your unsaved changes, including the role, duration and reason. You’ll return to this user’s roles to start again.'
          : confirm ? 'Signing in discards unsaved changes. You’ll return here to review and submit again.'
          : notice ? notice
          : grant && timeLeft ? 'Less than a minute left to approve. Sign in now to restart the five-minute window. Signing in clears your selections and reason.'
          : timeLeft ? `${timeLeft} for administrative approval. Please submit before ${formatDateTime(deadline)}.`
          : review ? 'Sign in again. You’ll have five minutes to approve or deny requests.'
          : grant ? 'Sign in first for temporary or unrestricted access. You’ll have five minutes to grant it.'
          : 'If this change needs administrative approval, sign in again and submit within five minutes.'}
      </Text>
      {confirm && <Button autoFocus aria-describedby={messageId} type="button" variant="default" mih={44} disabled={pending} onClick={() => {
        setConfirm(false);
        setFailed(false);
        signIn.current?.focus();
      }}>{readOnly ? 'Cancel' : 'Keep editing'}</Button>}
      <Button ref={signIn} aria-describedby={messageId} type="button" size="sm" mih={44} variant={confirm || !timeLeft ? 'filled' : 'subtle'} loading={pending}
        onClick={async () => {
          if (!review && !confirm) { setConfirm(true); return; }
          setPending(true);
          setFailed(false);
          try { await approval.reauthenticate(requestId); }
          catch { setFailed(true); }
          finally { setPending(false); }
        }}>{confirm ? 'Continue to sign-in' : 'Sign in again'}</Button>
    </Group>
    {failed && <Text size="sm" role="alert" c="red">Could not start sign-in. {!review && 'Your edits are still here. '}Try again.</Text>}
  </Stack>;
}
