import type { AdminApiClient, PaginatedResponse } from './index';

export type AuditEntry = {
  id: string;
  timestamp: string;
  userId: string;
  action: string;
  entityType: string;
  entityId: string;
  details: string | null;
  beforeState: string | null;
  afterState: string | null;
};

export type AuditEntryListParams = {
  page?: number;
  pageSize?: number;
  from?: string;
  to?: string;
  userId?: string;
  action?: string;
  entityType?: string;
  entityId?: string;
  search?: string;
};

export type AuditEntryListResponse = PaginatedResponse<AuditEntry> & {
  hasPreviousPage?: boolean;
  hasNextPage?: boolean;
};

export type AuditEntriesContract = {
  getAuditActions: () => Promise<string[]>;
  getAuditEntries: (params?: AuditEntryListParams) => Promise<AuditEntryListResponse>;
};

export function createAuditEntriesContract(client: AdminApiClient): AuditEntriesContract {
  return {
    getAuditActions: () => client.get<string[]>('/api/admin/audit-entries/actions'),
    getAuditEntries: (params) => client.get<AuditEntryListResponse>('/api/admin/audit-entries', params),
  };
}
