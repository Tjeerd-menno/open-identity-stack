import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import type { EffectiveAccessReport } from '@openidentitystack/admin-api-client';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { effectiveAccessCsv } from './effective-access-csv';
import EffectiveAccess from './EffectiveAccess';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

const report: EffectiveAccessReport = {
  resourceId: 'orders', permission: 'orders:invoice:read', revision: 'original', totalCount: 1,
  evaluatedAt: '2026-12-01T10:00:00Z',
  items: [{
    principalId: 'u1', displayName: 'Alex', applicationId: 'web', clientId: 'store', principalType: 'user', grantId: 'grant',
    paths: [
      { source: 'direct', role: 'reader', roleId: 'r' },
      { source: 'scim', group: 'Finance', groupId: 'g', role: 'reader', directory: 'staff', directoryGroupId: 'external' },
      { source: 'scim', group: 'Finance', groupId: 'g', role: 'writer', directory: 'staff', directoryGroupId: 'external' },
    ],
  }],
};

beforeEach(() => {
  resetApiMocks();
  mockApi.applications.listProtectedResources.mockResolvedValue([
    { id: 'orders', displayName: 'Orders', scope: 'store', permissionNamespaces: ['orders'] },
  ]);
  mockApi.applications.listEffectiveAccess.mockResolvedValue(report);
});

async function search() {
  const user = userEvent.setup();
  renderManagementWeb(<EffectiveAccess applicationId="web" clientId="store" initialResource="orders" />, { auth: makeAuth() });
  await user.type(await screen.findByLabelText(/Permission key/), report.permission);
  await user.click(screen.getByRole('button', { name: 'Find access' }));
  return user;
}

it('opens across applications, filters on the server and checks the revision before a contribution preview', async () => {
  const user = await search();
  await screen.findByText('Alex');
  expect(mockApi.applications.listEffectiveAccess).toHaveBeenCalledWith('orders', { applicationId: undefined, permission: report.permission }, 1, undefined);
  await user.selectOptions(screen.getByLabelText('Application scope'), 'web');
  await user.selectOptions(screen.getByLabelText('Assignment source'), 'scim');
  const button = await screen.findByRole('button', { name: /View paths for Alex/ });
  await user.click(button);
  await user.click(screen.getAllByRole('button', { name: 'Preview removal of SCIM' })[0]);
  expect(await screen.findByText('Access retained through Direct role → reader')).toBeVisible();
  expect(mockApi.applications.listEffectiveAccess).toHaveBeenLastCalledWith('orders',
    { applicationId: 'web', permission: report.permission, source: 'scim' }, 1, 'original');
  await user.keyboard('{Escape}');
  await waitFor(() => expect(button).toHaveFocus());
  expect(screen.getByLabelText('Assignment source')).toHaveValue('scim');
});

it('hides the inventory when export authorization is lost', async () => {
  mockApi.applications.exportEffectiveAccess.mockRejectedValue({ title: 'Forbidden', status: 403 });
  const user = await search();
  await user.click(await screen.findByRole('button', { name: 'Export CSV' }));
  expect(await screen.findByText(/no longer have permission/)).toBeVisible();
  expect(screen.queryByText('Alex')).toBeNull();
});

it('quotes each CSV field, neutralizes formulas and refuses incomplete reports', () => {
  const csv = effectiveAccessCsv({ ...report, items: [{ ...report.items[0], displayName: '=foo,"value"\nnext' }] });
  expect(csv).toContain(`"'=foo,""value""\nnext"`);
  expect(csv.match(/"u1"/g)).toHaveLength(3);
  expect(csv).not.toContain('undefined');
  expect(() => effectiveAccessCsv({ ...report, totalCount: 2 })).toThrow(/Incomplete/);
});
