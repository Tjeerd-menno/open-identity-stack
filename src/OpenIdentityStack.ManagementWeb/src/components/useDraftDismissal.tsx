import { useState } from 'react';
import { ConfirmModal } from './ConfirmModal';
import { UnsavedChanges } from './UnsavedChanges';

export function useDraftDismissal(dirty: boolean, onClose: () => void, title: string) {
  const [confirming, setConfirming] = useState(false);
  const [leaving, setLeaving] = useState(false);
  const requestClose = () => {
    // Let the current Escape event finish before the confirmation listens for it.
    if (dirty) requestAnimationFrame(() => setConfirming(true));
    else onClose();
  };
  return {
    modal: { onClose: requestClose, closeOnEscape: !confirming && !leaving },
    confirmation: <>
      {dirty && <UnsavedChanges subject="dialog" onLeavePrompt={setLeaving} />}
      <ConfirmModal opened={confirming && !leaving} title={title}
        message="Closing will discard your unsaved entries. Cancel to keep editing."
        confirmLabel="Discard draft" onClose={() => setConfirming(false)} onConfirm={onClose} />
    </>,
  };
}
