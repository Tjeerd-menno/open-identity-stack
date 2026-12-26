import { createContext, type ReactNode } from 'react';

export const ApprovalContext = createContext<{
  register: () => () => void;
  controls: ReactNode;
} | null>(null);
