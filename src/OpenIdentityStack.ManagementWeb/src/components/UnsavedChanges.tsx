import { createContext, useContext, useEffect, useRef, useState, type Dispatch, type ReactNode, type SetStateAction } from 'react';
import { useBeforeUnload, useBlocker } from 'react-router';
import { ConfirmModal } from '@/components/ConfirmModal';

type Draft = { subject: string; onLeavePrompt?: (open: boolean) => void };
const Drafts = createContext<Dispatch<SetStateAction<Draft[]>> | null>(null);

// Keep one route blocker and its dialog outside the individual tab panels.
export function UnsavedChangesGroup({ children, locked = false }: { children: ReactNode; locked?: boolean }) {
  const [drafts, setDrafts] = useState<Draft[]>([]);
  return <Drafts value={setDrafts}>
    {children}
    {(locked || drafts.length > 0) && <LeaveGuard subject={drafts.map(d => d.subject).join(' and ')}
      onLeavePrompt={drafts.find(d => d.onLeavePrompt)?.onLeavePrompt} locked={locked} />}
  </Drafts>;
}

export function UnsavedChanges({ subject, onLeavePrompt }: Draft) {
  const setDrafts = useContext(Drafts);
  useEffect(() => {
    if (!setDrafts) return;
    const draft = { subject, onLeavePrompt };
    setDrafts(current => [...current, draft]);
    return () => setDrafts(current => current.filter(item => item !== draft));
  }, [setDrafts, subject, onLeavePrompt]);
  return setDrafts ? null : <LeaveGuard subject={subject} onLeavePrompt={onLeavePrompt} />;
}

function LeaveGuard({ subject, onLeavePrompt, locked = false }: Draft & { locked?: boolean }) {
  const blocker = useBlocker(({ currentLocation, nextLocation }) => {
    if (locked) return true;
    if (currentLocation.pathname === nextLocation.pathname) return false;
    // Suspend the draft's Escape handler as soon as navigation is intercepted.
    onLeavePrompt?.(true);
    return true;
  });
  useBeforeUnload(event => event.preventDefault());
  useEffect(() => {
    if (locked && blocker.state === 'blocked') blocker.reset();
  }, [blocker, locked]);
  const cancelled = useRef(false);
  useEffect(() => {
    if (blocker.state !== 'unblocked' || !cancelled.current) return;
    cancelled.current = false;
    // Wait for the dialog to unmount. Its original sidebar link may now be inert.
    requestAnimationFrame(() => {
      if (document.activeElement === document.body) {
        document.querySelector<HTMLElement>('button[aria-controls="management-sidebar"]')?.focus();
      }
    });
  }, [blocker.state]);
  if (locked || blocker.state !== 'blocked') return null;
  return <ConfirmModal opened title={`Discard unsaved ${subject} changes?`}
    message="Leaving this page will discard your edits. Cancel to keep editing."
    confirmLabel="Discard and leave" onClose={() => { cancelled.current = true; onLeavePrompt?.(false); blocker.reset(); }} onConfirm={blocker.proceed} />;
}
