import type { AdminApiClient, EffectiveAccessPath } from '@openidentitystack/admin-api-client';

export type Review = {
  id: string; scope: string; target: string; state: string; revision: number; dueAt: number; openedAt: number | null;
  overdue: boolean; total: number; unassigned: number; counts: Record<string, number>;
  intervalDays: number; nextRun: number | null; paused: boolean;
};
export type Evidence = {
  principal: string; principalId: string; source: string; assignmentId: string; paths: EffectiveAccessPath[];
  permissions: string[]; retained: string[]; protected: boolean; rolePermissions: Record<string, string[]>;
  effects: { clientId: string; permission: string; revision: number }[];
};
export type ReviewItem = {
  id: string; revision: number; status: string; reviewerId: string | null; eligible: boolean;
  snapshot: Evidence; decision: string | null; reason: string | null; outcome: string | null;
};
type Draft = { scope: string; targetId: string; dueAt: string; reviewerId: string | null; intervalDays: number };
const root = '/api/admin/access-reviews';
const inbox = root + '/inbox';

export function accessReviews(client: AdminApiClient) {
  return {
    list: (manage: boolean) => client.get<Review[]>(manage ? root : inbox),
    page: (manage: boolean, id: string, page: number, status: string) =>
      client.get<{ review: Review; total: number; items: ReviewItem[] }>(`${manage ? root : inbox}/${id}`, { page, status }),
    create: (draft: Draft) => client.post<Review>(root, draft),
    transition: ({ id, revision }: Review, action: string) => client.post<void>(`${root}/${id}/${action}`, { revision }),
    assign: (id: string, item: ReviewItem, reviewerId: string | null) =>
      client.post<void>(`${root}/${id}/items/${item.id}/assign`, { revision: item.revision, reviewerId }),
    preview: (id: string, item: string) =>
      client.get<{ current: Evidence | null; stale: boolean }>(`${inbox}/${id}/items/${item}`),
    decide: (id: string, item: ReviewItem, decision: string, reason: string) =>
      client.post<void>(`${inbox}/${id}/items/${item.id}/decision`, { revision: item.revision, decision, reason }),
    apply: (id: string, item: ReviewItem) =>
      client.post<void>(`${root}/${id}/items/${item.id}/apply`, { revision: item.revision }, undefined,
        { action: 'Approve removal', effect: `Remove the ${item.snapshot.source} assignment for ${item.snapshot.principal}. Other access paths remain.` }),
    export: (id: string) => client.get<unknown>(`${root}/${id}/evidence`),
  };
}
