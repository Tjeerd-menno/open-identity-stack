import { beforeEach, describe, expect, it, vi } from 'vitest';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { getAllRoles } from './roles';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

describe('getAllRoles', () => {
  beforeEach(() => {
    resetApiMocks();
  });

  it('returns single-page results without extra requests', async () => {
    mockApi.roles.getRoles.mockResolvedValue({
      items: [{ id: 'r1', name: 'admin', displayName: 'Admin', isSystemRole: true, isActive: true, permissions: [] }],
      totalCount: 1,
      page: 1,
      pageSize: 100,
      totalPages: 1,
    });

    const roles = await getAllRoles();
    expect(roles.map((r) => r.id)).toEqual(['r1']);
    expect(mockApi.roles.getRoles).toHaveBeenCalledTimes(1);
  });

  it('fetches remaining pages concurrently with bounded concurrency while preserving order', async () => {
    let inFlight = 0;
    let peakInFlight = 0;

    mockApi.roles.getRoles.mockImplementation(async ({ page }: { page: number }) => {
      inFlight++;
      peakInFlight = Math.max(peakInFlight, inFlight);
      // Reverse response timing so out-of-order completion still validates ordering.
      await new Promise((resolve) => setTimeout(resolve, (11 - page) * 2));
      inFlight--;
      return {
        items: [{ id: `role-p${page}`, name: `p${page}`, displayName: `Page ${page}`, isSystemRole: false, isActive: true, permissions: [] }],
        totalCount: 10,
        page,
        pageSize: 100,
        totalPages: 10,
      };
    });

    const roles = await getAllRoles();
    expect(roles.map((r) => r.id)).toEqual([
      'role-p1', 'role-p2', 'role-p3', 'role-p4', 'role-p5',
      'role-p6', 'role-p7', 'role-p8', 'role-p9', 'role-p10',
    ]);
    expect(peakInFlight).toBeGreaterThan(1);
    expect(peakInFlight).toBeLessThanOrEqual(6);
  });
});
