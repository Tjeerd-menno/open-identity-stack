import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';

export const ApprovalContext = createContext<{
  register: () => () => void;
  controls: ReactNode;
  reviewingRequest?: string;
  authenticatedAt?: number;
  reauthenticate: (requestId?: string) => Promise<void>;
} | null>(null);

// OIDC auth_time is advisory. Only the server can authorize an approval.
export function useApprovalWindow(precise = false) {
  const approval = useContext(ApprovalContext);
  const [now, setNow] = useState(Date.now);
  const signedIn = (approval?.authenticatedAt ?? 0) * 1000;
  const deadline = signedIn + 300_000;
  const remaining = signedIn <= now ? deadline - now : 0;
  useEffect(() => {
    if (!Number.isFinite(deadline) || now >= deadline) return;
    // Keep approvals unavailable until the browser catches up to the issuer.
    const next = signedIn > now ? signedIn : deadline;
    const timer = setTimeout(() => setNow(Date.now()), Math.min(precise ? 1000 : 15_000, Math.max(0, next - Date.now())));
    return () => clearTimeout(timer);
  }, [deadline, signedIn, now, precise]);
  const minutes = Math.floor(remaining / 60_000);
  const seconds = Math.ceil(remaining / 1000);
  return {
    approval,
    deadline,
    expiring: remaining > 0 && remaining < 60_000,
    timeLeft: remaining <= 0 ? null
      : precise ? `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')} left`
      : minutes ? `${minutes} min left` : 'Less than a minute left',
  };
}
