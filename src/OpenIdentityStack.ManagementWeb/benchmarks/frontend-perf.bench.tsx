import { act, cleanup, fireEvent, screen, waitFor } from '@testing-library/react';
import { QueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { Route, Routes, useNavigate } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  hasAnyPermission,
  hasEveryPermission,
  hasPermission,
} from '@openidentitystack/admin-api-client';
import { IdentityClient } from '@openidentitystack/client';
import { IdentityProvider, PermissionGateView } from '@openidentitystack/react';
import { PermissionsDetailPage } from '@/features/permissions/PermissionsDetailPage';
import ProvisioningPage from '@/features/provisioning/ProvisioningPage';
import MailTemplatesPage from '@/features/settings/MailTemplatesPage';
import { templateDiff } from '@/features/settings/templateDiff';
import { UserDetailPage } from '@/features/users/UserDetailPage';
import { AuthProvider, useAuth } from '@/lib/auth';
import { formatDateTime, getInitials } from '@/lib/format';
import { getAllRoles } from '@/lib/roles';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';

type MockOidcUser = {
  expired: boolean;
  access_token: string;
  profile: Record<string, unknown>;
};

let oidcGetUserImpl: () => Promise<MockOidcUser | null> = async () => ({
  expired: false,
  access_token: 'bench-token',
  profile: { sub: 'operator-1', name: 'Bench Operator' },
});

vi.mock('oidc-client-ts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('oidc-client-ts')>();
  return {
    ...actual,
    WebStorageStateStore: vi.fn(),
    UserManager: vi.fn(function UserManagerMock(this: Record<string, unknown>) {
      this.getUser = vi.fn(() => oidcGetUserImpl());
      this.signinRedirect = vi.fn(async () => {});
      this.removeUser = vi.fn(async () => {});
      this.signinCallback = vi.fn(async () => {});
      this.signinSilentCallback = vi.fn(async () => {});
      this.signoutRedirect = vi.fn(async () => {});
      this.events = {
        addUserLoaded: vi.fn(() => () => {}),
        addUserUnloaded: vi.fn(() => () => {}),
        addAccessTokenExpired: vi.fn(() => () => {}),
      };
    }),
  };
});

vi.mock('@/lib/api', async () => ({
  api: (await import('@/test/mock-api')).mockApi,
  getApiErrorMessage: (error: unknown) => (error instanceof Error ? error.message : String(error)),
  setAccessTokenProvider: vi.fn(),
  setUnauthorizedHandler: vi.fn(),
  setAdministrativeApprovalHandler: vi.fn(),
}));

function summarize(samples: number[]) {
  const sorted = [...samples].sort((a, b) => a - b);
  const sum = sorted.reduce((acc, v) => acc + v, 0);
  const mid = Math.floor(sorted.length / 2);
  const median = sorted.length % 2 === 0 ? (sorted[mid - 1] + sorted[mid]) / 2 : sorted[mid];
  const mean = sum / sorted.length;
  const p95 = sorted[Math.min(sorted.length - 1, Math.ceil(sorted.length * 0.95) - 1)];
  return {
    n: sorted.length,
    medianMs: Number(median.toFixed(3)),
    meanMs: Number(mean.toFixed(3)),
    minMs: Number(sorted[0].toFixed(3)),
    maxMs: Number(sorted[sorted.length - 1].toFixed(3)),
    p95Ms: Number(p95.toFixed(3)),
  };
}

function delay(ms: number) {
  return new Promise<void>((resolve) => setTimeout(resolve, ms));
}

function report(id: string, data: Record<string, unknown>) {
  console.log(`BENCH_RESULT ${JSON.stringify({ id, ...data })}`);
}

describe('Frontend performance benchmarks (C1-C10)', () => {
  afterEach(() => {
    cleanup();
    resetApiMocks();
  });

  it('C1: AuthProvider route navigation storm (/api/me, getUser, AuthContext churn)', async () => {
    const routes = [
      '/users',
      '/roles',
      '/groups',
      '/applications',
      '/sessions',
      '/providers',
      '/audit-entries',
      '/users?page=2',
      '/roles?search=admin',
      '/',
    ];

    const runOnce = async () => {
      resetApiMocks();
      let getUserCalls = 0;
      let contextValueChanges = 0;
      let lastAuthRef: unknown = null;
      let navigateFn: ((to: string) => void) | null = null;
      let pendingMe = 0;

      oidcGetUserImpl = async () => {
        getUserCalls++;
        const serialized = JSON.stringify({
          expired: false,
          access_token: 'bench-token',
          profile: { sub: 'operator-1', name: 'Bench Operator' },
        });
        return JSON.parse(serialized) as MockOidcUser;
      };

      mockApi.currentUser.getCurrentUser.mockImplementation(async () => {
        pendingMe++;
        try {
          await delay(15);
          return {
            subject: 'operator-1',
            userName: 'operator',
            displayName: 'Bench Operator',
            email: 'operator@example.com',
            permissions: ['users:read', 'roles:read', 'groups:read'],
          };
        } finally {
          pendingMe--;
        }
      });

      function NavHarness() {
        const auth = useAuth();
        const navigate = useNavigate();
        navigateFn = navigate;
        useEffect(() => {
          if (auth !== lastAuthRef) {
            lastAuthRef = auth;
            contextValueChanges++;
          }
        }, [auth]);
        return <div data-testid="ready">{String(!auth.isLoading)}</div>;
      }

      const start = performance.now();
      renderManagementWeb(
        <AuthProvider>
          <NavHarness />
        </AuthProvider>,
        { initialEntries: ['/'] }
      );
      await waitFor(() => expect(screen.getByTestId('ready')).toHaveTextContent('true'), { interval: 5 });

      for (const path of routes) {
        await act(async () => {
          navigateFn!(path);
          await Promise.resolve();
        });
        if (pendingMe > 0) {
          await waitFor(() => expect(pendingMe).toBe(0), { interval: 5 });
        }
      }

      const elapsedMs = performance.now() - start;
      const apiCalls = mockApi.currentUser.getCurrentUser.mock.calls.length;
      cleanup();
      return { elapsedMs, apiCalls, getUserCalls, contextValueChanges };
    };

    await runOnce(); // warmup
    const samples: number[] = [];
    let apiCalls = 0;
    let getUserCalls = 0;
    let contextValueChanges = 0;
    for (let i = 0; i < 5; i++) {
      const r = await runOnce();
      samples.push(r.elapsedMs);
      apiCalls = r.apiCalls;
      getUserCalls = r.getUserCalls;
      contextValueChanges = r.contextValueChanges;
    }

    report('C1_auth_navigation', {
      ...summarize(samples),
      meApiCalls: apiCalls,
      getUserCalls,
      contextValueChanges,
    });
  });

  it('C2: PermissionsDetailPage initial admin load (History & Diagnostics lazy tabs)', async () => {
    const runOnce = async () => {
      resetApiMocks();
      let totalRequests = 0;

      mockApi.applicationPermissions.getRegisteredApplication.mockImplementation(async () => {
        totalRequests++;
        await delay(15);
        return {
          id: 'reg-1',
          displayName: 'Orders API',
          applicationIdentifier: 'orders-api',
          status: 'Active',
          ownerType: 'Group',
          ownerId: 'platform',
          concurrencyToken: 1,
          permissions: [{ id: 'p1', fullPermissionKey: 'orders:read', displayName: 'Read orders', category: 'Orders' }],
          maintainers: [],
        };
      });
      mockApi.applicationPermissions.getApplicationPermissionHistory.mockImplementation(async () => {
        totalRequests++;
        await delay(25);
        return { removedPermissions: [] };
      });
      mockApi.applicationPermissions.getApplicationPermissionDiagnostics.mockImplementation(async () => {
        totalRequests++;
        await delay(40);
        return { issues: [] };
      });

      const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
      const start = performance.now();
      renderManagementWeb(
        <Routes>
          <Route path="/application-permissions/:registrationId" element={<PermissionsDetailPage />} />
        </Routes>,
        {
          auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:admin'] }),
          initialEntries: ['/application-permissions/reg-1'],
          queryClient,
        }
      );
      await waitFor(() => expect(screen.getByRole('heading', { name: 'Orders API' })).toBeInTheDocument(), { interval: 5 });
      await waitFor(() => expect(queryClient.isFetching()).toBe(0), { interval: 5 });
      const elapsedMs = performance.now() - start;
      const historyCalls = mockApi.applicationPermissions.getApplicationPermissionHistory.mock.calls.length;
      const diagnosticsCalls = mockApi.applicationPermissions.getApplicationPermissionDiagnostics.mock.calls.length;
      cleanup();
      return { elapsedMs, totalRequests, historyCalls, diagnosticsCalls };
    };

    await runOnce();
    const samples: number[] = [];
    let last = { totalRequests: 0, historyCalls: 0, diagnosticsCalls: 0 };
    for (let i = 0; i < 7; i++) {
      const r = await runOnce();
      samples.push(r.elapsedMs);
      last = r;
    }

    report('C2_permissions_detail_initial_load', {
      ...summarize(samples),
      initialApiRequests: last.totalRequests,
      eagerHistoryCalls: last.historyCalls,
      eagerDiagnosticsCalls: last.diagnosticsCalls,
    });
  });

  it('C3: UserDetailPage initial load (Profile tab eager getAllRoles fetch)', async () => {
    const runOnce = async () => {
      resetApiMocks();
      let getRolesCalls = 0;
      let totalRequests = 0;

      mockApi.users.getUser.mockImplementation(async () => {
        totalRequests++;
        await delay(10);
        return {
          id: 'u1',
          email: 'ada@northwind.io',
          displayName: 'Ada Lovelace',
          status: 'Active',
          createdAt: '2026-06-01T00:00:00Z',
          mfaEnabled: true,
          lastLoginAt: '2026-06-20T00:00:00Z',
          modifiedAt: null,
          profile: {},
        };
      });
      mockApi.users.getOnboarding.mockImplementation(async () => {
        totalRequests++;
        await delay(10);
        return { id: 'u1', displayName: 'Ada Lovelace', state: 'Completed', expiresAt: null };
      });
      mockApi.users.getUserRoles.mockImplementation(async () => {
        totalRequests++;
        await delay(10);
        return [];
      });
      mockApi.users.getUserGroups.mockImplementation(async () => {
        totalRequests++;
        await delay(10);
        return [];
      });
      mockApi.users.getUserUpstreamIdentities.mockImplementation(async () => {
        totalRequests++;
        await delay(10);
        return [];
      });
      mockApi.roles.getRoles.mockImplementation(async ({ page: p = 1 } = {}) => {
        totalRequests++;
        getRolesCalls++;
        await delay(20);
        const items = Array.from({ length: p === 3 ? 50 : 100 }, (_, idx) => ({
          id: `role-${(p - 1) * 100 + idx}`,
          name: `role-${(p - 1) * 100 + idx}`,
          displayName: `Role ${(p - 1) * 100 + idx}`,
          isSystemRole: false,
          isActive: true,
          permissions: [],
        }));
        return { items, totalCount: 250, page: p, pageSize: 100, totalPages: 3 };
      });

      const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
      const start = performance.now();
      renderManagementWeb(
        <Routes>
          <Route path="/users/:userId" element={<UserDetailPage />} />
        </Routes>,
        {
          auth: makeAuth(),
          initialEntries: ['/users/u1'],
          queryClient,
        }
      );
      await waitFor(() => expect(screen.getByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument(), { interval: 5 });
      await waitFor(() => expect(screen.getByText(/Sign-in setup/)).toBeInTheDocument(), { interval: 5 });
      await waitFor(() => expect(queryClient.isFetching()).toBe(0), { interval: 5 });
      const elapsedMs = performance.now() - start;
      cleanup();
      return { elapsedMs, totalRequests, getRolesCalls };
    };

    await runOnce();
    const samples: number[] = [];
    let last = { totalRequests: 0, getRolesCalls: 0 };
    for (let i = 0; i < 7; i++) {
      const r = await runOnce();
      samples.push(r.elapsedMs);
      last = r;
    }

    report('C3_user_detail_initial_load', {
      ...summarize(samples),
      initialTotalRequests: last.totalRequests,
      eagerGetRolesCalls: last.getRolesCalls,
    });
  });

  it('C4: getAllRoles() multi-page pagination latency (6 pages, 20ms RTT)', async () => {
    const setupMock = () => {
      resetApiMocks();
      mockApi.roles.getRoles.mockImplementation(async ({ page: p = 1 } = {}) => {
        await delay(20);
        const items = Array.from({ length: p === 6 ? 50 : 100 }, (_, idx) => ({
          id: `r-${(p - 1) * 100 + idx}`,
          name: `role-${(p - 1) * 100 + idx}`,
          displayName: `Role ${(p - 1) * 100 + idx}`,
          isSystemRole: false,
          isActive: true,
          permissions: [],
        }));
        return { items, totalCount: 550, page: p, pageSize: 100, totalPages: 6 };
      });
    };

    setupMock();
    await getAllRoles(); // warmup

    const samples: number[] = [];
    for (let i = 0; i < 9; i++) {
      setupMock();
      const start = performance.now();
      const roles = await getAllRoles();
      samples.push(performance.now() - start);
      expect(roles).toHaveLength(550);
    }

    report('C4_get_all_roles_latency', {
      ...summarize(samples),
      pages: 6,
      simulatedRttMs: 20,
    });
  });

  it('C5: templateDiff() CPU latency on realistic ~550-token email templates (within LCS cap)', () => {
    const paragraphs = Array.from({ length: 8 }, (_, i) =>
      `Section ${i + 1}: Your temporary access request {{request_id}} for role {{role_name}} covers operational maintenance ` +
      `within the production environment and expires automatically after {{duration_minutes}} minutes from approval.`
    );
    const before =
      `Hello {{requester_name}},\n\n` +
      `Your access request {{request_id}} has been submitted for administrator review.\n\n` +
      paragraphs.join('\n\n') +
      `\n\nPlease review the request at {{review_url}} before the link expires.\nRegards,\nIdentity Operations`;
    const after =
      `Hello {{requester_name}},\n\n` +
      `Your urgent access request {{request_id}} has been queued for security review.\n\n` +
      paragraphs.map((p, i) => (i === 4 ? p.replace('operational maintenance', 'scheduled incident remediation') : p)).join('\n\n') +
      `\n\nPlease inspect the status at {{account_url}} at any time.\nRegards,\nPlatform Security`;

    const check = templateDiff(before, after);
    expect(check.left.some((seg) => !seg.changed && seg.text.includes('Section 2'))).toBe(true);

    for (let w = 0; w < 5; w++) templateDiff(before, after);

    const samples: number[] = [];
    const batch = 10;
    for (let run = 0; run < 15; run++) {
      const start = performance.now();
      for (let i = 0; i < batch; i++) {
        const res = templateDiff(before, after);
        if (!res.left.length) throw new Error('unexpected');
      }
      samples.push((performance.now() - start) / batch);
    }

    report('C5_template_diff_cpu', {
      ...summarize(samples),
      unit: 'ms/diff',
      beforeLengthChars: before.length,
      afterLengthChars: after.length,
    });
  });

  it('C6: MailTemplatesPage initial preview latency & tab-switch preview POST elimination', async () => {
    const templates = [
      {
        draft: { kind: 'submitted' as const, revision: 'rev-1', subject: 'New request {{request_id}}', body: 'Review at {{review_url}}' },
        defaults: { subject: 'New request {{request_id}}', body: 'Review at {{review_url}}' },
        fields: ['request_id', 'review_url'],
      },
      {
        draft: { kind: 'approved' as const, revision: 'rev-1', subject: 'Approved {{request_id}}', body: 'Approved for {{duration_minutes}}' },
        defaults: { subject: 'Approved {{request_id}}', body: 'Approved for {{duration_minutes}}' },
        fields: ['request_id', 'duration_minutes'],
      },
      {
        draft: { kind: 'denied' as const, revision: 'rev-1', subject: 'Denied {{request_id}}', body: 'Denied for {{role_name}}' },
        defaults: { subject: 'Denied {{request_id}}', body: 'Denied for {{role_name}}' },
        fields: ['request_id', 'role_name'],
      },
    ];

    const runOnce = async () => {
      resetApiMocks();
      let previewCalls = 0;
      mockApi.settings.getMailTemplates.mockResolvedValue(templates);
      mockApi.settings.getEmailSettings.mockResolvedValue({
        revision: 'settings-rev-1',
        enabled: true,
        host: 'smtp.example.org',
        port: 587,
        username: null,
        from: 'noreply@example.org',
        administrators: ['admin@example.org'],
        reviewUrl: 'https://admin.example.org/access-requests',
        accountUrl: 'https://login.example.org/Account/AccessRequests',
        hasPassword: false,
      });
      mockApi.settings.previewMailTemplate.mockImplementation(async (draft: { kind: string; subject: string; body: string }) => {
        previewCalls++;
        await delay(10);
        return { subject: `Preview(${draft.kind}): ${draft.subject}`, body: `Rendered ${draft.body}` };
      });

      const start = performance.now();
      renderManagementWeb(<MailTemplatesPage />, { auth: makeAuth() });

      // Wait for initial submitted preview
      await waitFor(() => expect(screen.getByText(/Preview\(submitted\)/)).toBeInTheDocument(), { interval: 5 });
      const initialPreviewMs = performance.now() - start;

      // Switch across Approved -> Denied -> New request -> Approved -> Denied (6 total tab views)
      fireEvent.click(screen.getByRole('tab', { name: 'Approved' }));
      await waitFor(() => expect(screen.getByText(/Preview\(approved\)/)).toBeInTheDocument(), { interval: 5 });

      fireEvent.click(screen.getByRole('tab', { name: 'Denied' }));
      await waitFor(() => expect(screen.getByText(/Preview\(denied\)/)).toBeInTheDocument(), { interval: 5 });

      const tabSequence = ['New request', 'Approved', 'Denied', 'New request'];
      for (const tabName of tabSequence) {
        const beforeCount = previewCalls;
        fireEvent.click(screen.getByRole('tab', { name: tabName }));
        // Wait briefly past debounce window only if a new call could be scheduled on baseline
        await delay(340);
        void beforeCount;
      }

      const totalSessionMs = performance.now() - start;
      cleanup();
      return { initialPreviewMs, totalSessionMs, previewCalls };
    };

    await runOnce(); // warmup
    const initialSamples: number[] = [];
    let previewCalls = 0;
    for (let i = 0; i < 5; i++) {
      const r = await runOnce();
      initialSamples.push(r.initialPreviewMs);
      previewCalls = r.previewCalls;
    }

    report('C6_mail_templates_preview', {
      ...summarize(initialSamples),
      metric: 'initialPreviewLatencyMs',
      previewApiCallsAcross7TabViews: previewCalls,
    });
  });

  it('C7: permission-semantics.ts repeated gate evaluation CPU time', () => {
    const granted = Object.freeze([
      'users:read', 'users:write', 'users:disable', 'users:reset-password',
      'roles:read', 'roles:write', 'roles:assign',
      'groups:read', 'groups:write', 'groups:manage-members',
      'applications:read', 'applications:write', 'applications:manage-credentials',
      'application-permissions:read', 'application-permissions:write',
      'sessions:read', 'sessions:revoke',
      'providers:read', 'providers:write',
      'audit-logs:read', 'system:settings', 'system:metrics',
      'orders:invoices:*', 'orders:shipments:read', 'orders:shipments:write',
      'billing:accounts:read', 'billing:accounts:write', 'billing:reports:*',
      'inventory:items:read', 'inventory:items:write', 'inventory:warehouses:read',
      'crm:contacts:read', 'crm:contacts:write', 'crm:deals:*',
      'hr:employees:read', 'hr:payroll:read', 'support:tickets:*',
      'analytics:dashboards:read', 'analytics:exports:read', 'notifications:templates:write',
    ]);

    const requiredSingle = [
      'users:read', 'users:delete', 'roles:read', 'roles:delete',
      'groups:read', 'groups:delete', 'applications:read', 'applications:delete',
      'application-permissions:admin', 'sessions:revoke', 'providers:delete',
      'audit-logs:read', 'system:settings', 'orders:invoices:refund',
      'billing:reports:export', 'crm:deals:approve', 'hr:payroll:write',
      'support:tickets:close', 'inventory:warehouses:write', 'analytics:exports:delete',
    ];
    const requiredAny = [
      ['users:delete', 'users:write'],
      ['providers:delete', 'system:settings'],
      ['hr:payroll:write', 'inventory:warehouses:write'],
    ];
    const requiredEvery = [
      ['users:read', 'groups:read', 'roles:read', 'audit-logs:read', 'application-permissions:read'],
      ['users:read', 'roles:read', 'roles:assign'],
      ['orders:invoices:read', 'billing:reports:read', 'crm:deals:read'],
    ];

    const runBatch = () => {
      let truthy = 0;
      for (let iter = 0; iter < 500; iter++) {
        for (const req of requiredSingle) if (hasPermission(granted as string[], req)) truthy++;
        for (const reqs of requiredAny) if (hasAnyPermission(granted as string[], reqs)) truthy++;
        for (const reqs of requiredEvery) if (hasEveryPermission(granted as string[], reqs)) truthy++;
      }
      return truthy;
    };

    for (let w = 0; w < 5; w++) runBatch();

    const samples: number[] = [];
    for (let run = 0; run < 15; run++) {
      const start = performance.now();
      const hits = runBatch();
      samples.push(performance.now() - start);
      expect(hits).toBeGreaterThan(0);
    }

    report('C7_permission_semantics_cpu', {
      ...summarize(samples),
      checksPerSample: 500 * (requiredSingle.length + requiredAny.length + requiredEvery.length),
      grantedCount: granted.length,
    });
  });

  it('C8: ProvisioningPage Correlation ID typing with 100 preview changes & 100 target groups', async () => {
    const targets = Array.from({ length: 100 }, (_, i) => ({ id: `tg-${i}`, name: `Local Group ${i}` }));
    const groups = Array.from({ length: 40 }, (_, i) => ({
      id: `eg-${i}`,
      source: 'okta-scim',
      externalId: `ext-${i}`,
      displayName: `External Team ${i}`,
      localGroupId: `tg-${i}`,
      revision: 3,
    }));
    const changes = Array.from({ length: 100 }, (_, i) => ({
      userId: `user-${String(i).padStart(4, '0')}`,
      addGroup: `tg-${(i * 7) % 100}`,
      removeGroup: `tg-${(i * 11) % 100}`,
      added: ['orders:read'],
      removed: ['billing:read'],
      retained: ['users:read'],
    }));

    const runOnce = async () => {
      resetApiMocks();
      mockApi.provisioning.inventory.mockResolvedValue({
        sources: ['okta-scim'],
        groups,
        targets,
      });
      mockApi.provisioning.history.mockResolvedValue({
        lastSuccess: '2026-06-25T10:00:00Z',
        events: [],
      });
      mockApi.provisioning.preview.mockResolvedValue({
        revision: 'rev-1',
        conflict: null,
        permissions: ['orders:read', 'users:read'],
        changes,
      });

      renderManagementWeb(<ProvisioningPage />, { auth: makeAuth() });
      const extInput = await screen.findByRole('combobox', { name: 'External group' });
      fireEvent.click(extInput);
      fireEvent.click(await screen.findByText('External Team 0 · ext-0'));
      fireEvent.click(await screen.findByRole('button', { name: 'Preview impact' }));
      await screen.findByText('user-0099');

      const corrInput = screen.getByLabelText('Correlation ID');
      const text = 'corr-12345';
      const start = performance.now();
      for (let i = 1; i <= text.length; i++) {
        fireEvent.change(corrInput, { target: { value: text.slice(0, i) } });
      }
      const elapsedMs = performance.now() - start;
      cleanup();
      return elapsedMs;
    };

    await runOnce(); // warmup
    const samples: number[] = [];
    for (let i = 0; i < 9; i++) {
      samples.push(await runOnce());
    }

    report('C8_provisioning_correlation_typing', {
      ...summarize(samples),
      previewRows: 100,
      targetGroups: 100,
      keystrokes: 10,
    });
  });

  it('C9: @openidentitystack/react usePermissions listener & refetch deduplication', async () => {
    const issuer = 'https://issuer.test/';
    const runOnce = async () => {
      let focusListenersAdded = 0;
      let activeFocusListeners = 0;
      const origAdd = window.addEventListener.bind(window);
      const origRemove = window.removeEventListener.bind(window);
      const addSpy = vi.spyOn(window, 'addEventListener').mockImplementation((type, listener, options) => {
        if (type === 'focus') {
          focusListenersAdded++;
          activeFocusListeners++;
        }
        return origAdd(type, listener, options);
      });
      const removeSpy = vi.spyOn(window, 'removeEventListener').mockImplementation((type, listener, options) => {
        if (type === 'focus') activeFocusListeners--;
        return origRemove(type, listener, options);
      });

      let fetchCalls = 0;
      const origFetch = globalThis.fetch;
      globalThis.fetch = vi.fn(async () => {
        fetchCalls++;
        await delay(10);
        return new Response(
          JSON.stringify({
            resource: 'orders-api',
            issuer,
            subject: 'operator-1',
            actor: 'user',
            permissions: ['orders:read', 'orders:write'],
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } }
        );
      }) as typeof fetch;

      try {
        const client = new IdentityClient(
          {
            issuer,
            clientId: 'spa',
            callback: issuer,
            silentCallback: issuer,
            signedOut: issuer,
            resources: [{ scope: 'orders', audience: 'orders-api', api: 'https://orders.test/' }],
          },
          () => ({
            signinRedirect: async () => {},
            signinRedirectCallback: async () => ({
              profile: { iss: issuer, sub: 'operator-1' },
              access_token: 'opaque',
              expired: false,
            }) as never,
            signinSilent: async () => ({
              profile: { iss: issuer, sub: 'operator-1' },
              access_token: 'opaque',
              expired: false,
            }) as never,
            signinSilentCallback: async () => {},
            removeUser: async () => {},
            signoutRedirect: async () => {},
          })
        );
        await client.callback(issuer);

        const gate = { mode: 'any' as const, permissions: ['orders:read'] as [string, ...string[]] };
        let mountMore!: (n: number) => void;
        function App() {
          const [extra, setExtra] = useState(0);
          mountMore = setExtra;
          const gateIds = Array.from({ length: 10 + extra }, (_, idx) => `gate-${idx}`);
          return (
            <IdentityProvider client={client}>
              {gateIds.map((gateId) => (
                <PermissionGateView key={gateId} audience="orders-api" gate={gate}>
                  <span>{gateId}</span>
                </PermissionGateView>
              ))}
            </IdentityProvider>
          );
        }

        const start = performance.now();
        renderManagementWeb(<App />);
        await waitFor(() => expect(screen.getByText('gate-9')).toBeInTheDocument(), { interval: 5 });

        for (let step = 1; step <= 10; step++) {
          await act(async () => {
            mountMore(step);
          });
          await waitFor(() => expect(screen.getByText(`gate-${9 + step}`)).toBeInTheDocument(), { interval: 5 });
        }

        const peakActiveFocusListeners = activeFocusListeners;

        await act(async () => {
          window.dispatchEvent(new Event('focus'));
        });
        await waitFor(() => expect(client.getPermissions('orders-api').status).toBe('ready'), { interval: 5 });

        const elapsedMs = performance.now() - start;
        cleanup();
        return { elapsedMs, fetchCalls, focusListenersAdded, peakActiveFocusListeners };
      } finally {
        addSpy.mockRestore();
        removeSpy.mockRestore();
        globalThis.fetch = origFetch;
      }
    };

    await runOnce(); // warmup
    const samples: number[] = [];
    let last = { fetchCalls: 0, focusListenersAdded: 0, peakActiveFocusListeners: 0 };
    for (let i = 0; i < 7; i++) {
      const r = await runOnce();
      samples.push(r.elapsedMs);
      last = r;
    }

    report('C9_react_use_permissions', {
      ...summarize(samples),
      mePermissionsFetchCalls: last.fetchCalls,
      peakActiveFocusListeners: last.peakActiveFocusListeners,
      totalFocusListenerRegistrations: last.focusListenersAdded,
    });
  });

  it('C10: formatDateTime & getInitials repeated table-render CPU time', () => {
    const timestamps = Array.from({ length: 100 }, (_, i) =>
      `2026-06-${String((i % 28) + 1).padStart(2, '0')}T${String(i % 24).padStart(2, '0')}:${String((i * 7) % 60).padStart(2, '0')}:00Z`
    );
    const names = Array.from({ length: 100 }, (_, i) => `Operator Number${i} Smith`);

    const runBatch = () => {
      let chars = 0;
      for (let pass = 0; pass < 10; pass++) {
        for (let i = 0; i < 100; i++) {
          chars += formatDateTime(timestamps[i]).length;
          chars += getInitials(names[i]).length;
        }
      }
      return chars;
    };

    for (let w = 0; w < 5; w++) runBatch();

    const samples: number[] = [];
    for (let run = 0; run < 15; run++) {
      const start = performance.now();
      const chars = runBatch();
      samples.push(performance.now() - start);
      expect(chars).toBeGreaterThan(0);
    }

    report('C10_format_datetime_initials', {
      ...summarize(samples),
      callsPerSample: 1000,
    });
  });
});
