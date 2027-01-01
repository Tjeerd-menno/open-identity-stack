import type { AdminApiClient } from './index';

export type AuthenticationSettings = {
  defaultProviderId: string;
  isLocalDefault: boolean;
  localFallbackEnabled: boolean;
  updatedAt: string;
};

export type AuthenticationProvider = {
  id: string;
  name: string;
  displayName: string;
  type: 'local' | 'external';
  isActive: boolean;
};

export type SetDefaultProviderRequest = {
  providerId: string;
};

export type SetLocalFallbackRequest = {
  enabled: boolean;
};

export type HealthFinding = {
  id: string;
  category: string;
  target: string;
  severity: string;
  threshold: string;
  firstSeen: string;
  lastSeen: string;
  acknowledgedAt: string | null;
  acknowledgedThreshold: string | null;
  resolvedAt: string | null;
  unknown: boolean;
};

export type HealthHistory = {
  observations: { category: string; unknown: boolean; lastSuccess: string | null; attemptedAt: string }[];
  findings: HealthFinding[];
  deliveries: { findingId: string; status: string; notice: string; failures: number }[];
};

export type HealthPreferences = {
  revision: string;
  categories: string[];
  severities: string[];
  recipients: string[];
  recovery: boolean;
};

export type IdentityHealthReport = {
  checkedAt: string;
  credentialCount: number;
  expiredCredentialCount?: number;
  expiringCredentialCount?: number;
  temporaryRoles: number;
  credentialAlerts?: { applicationId: string; clientId: string; credentialId: string; thumbprint?: string | null; expiresAt: string }[] | null;
  temporaryGrants?: { userId: string; email: string; roleId: string; role: string; expiresAt: string }[] | null;
  checks: { id: string; title: string; status: 'healthy' | 'warning' | 'critical'; detail: string }[];
};

export type EmailSettings = {
  revision: string;
  enabled: boolean;
  host: string;
  port: number;
  username: string | null;
  from: string;
  administrators: string[];
  reviewUrl: string;
  accountUrl: string;
  hasPassword: boolean;
};

export type MailDelivery = {
  id: string;
  requestId: string | null;
  kind: string;
  recipient: string;
  status: 'pending' | 'failed' | 'sent' | 'skipped';
  failures: number;
  queuedAt: string;
  lastAttemptAt: string | null;
  sentAt: string | null;
  nextRetryAt: string | null;
  lastError: string | null;
  canRetry: boolean;
};

type MailHistory = { items: MailDelivery[]; total: number; page: number; pageSize: number; enabled: boolean };

export type MailContent = { subject: string; body: string };
export type MailDraft = MailContent & { kind: 'submitted' | 'approved' | 'denied'; revision: string };
export type MailTemplateView = { draft: MailDraft; defaults: MailContent; fields: string[] };

export type MailVersionInfo = {
  number: number;
  revision: string;
  publishedAt: string | null;
  publishedBy: string | null;
  restoredFrom: number | null;
};

export type SettingsContract = {
  getHealthAlerts: () => Promise<HealthHistory>;
  acknowledgeHealthAlert: (id: string, threshold: string) => Promise<void>;
  getHealthNotifications: () => Promise<HealthPreferences>;
  saveHealthNotifications: (input: HealthPreferences) => Promise<HealthPreferences>;
  getMailVersions: (kind: MailDraft['kind']) => Promise<MailVersionInfo[]>;
  getMailVersion: (kind: MailDraft['kind'], number: number) => Promise<MailDraft>;
  restoreMailVersion: (kind: MailDraft['kind'], number: number, currentRevision: string) => Promise<MailTemplateView>;
  getMailTemplates: () => Promise<MailTemplateView[]>;
  previewMailTemplate: (draft: MailDraft) => Promise<MailContent>;
  saveMailTemplate: (draft: MailDraft) => Promise<MailTemplateView>;
  testMailTemplate: (revision: string, recipient: string, template: MailDraft) => Promise<void>;
  getMailHistory: (status: string, page: number) => Promise<MailHistory>;
  retryMail: (id: string, failures: number) => Promise<void>;
  getEmailSettings: () => Promise<EmailSettings>;
  saveEmailSettings: (settings: EmailSettings, password?: string) => Promise<EmailSettings>;
  sendTestEmail: (revision: string, recipient: string) => Promise<void>;
  getIdentityHealth: (credentialPage?: number, grantPage?: number, credentialStatus?: 'expired' | 'expiring') => Promise<IdentityHealthReport>;
  getAuthenticationSettings: () => Promise<AuthenticationSettings>;
  getAuthenticationProviders: () => Promise<AuthenticationProvider[]>;
  setDefaultProvider: (data: SetDefaultProviderRequest) => Promise<AuthenticationSettings>;
  setLocalFallback: (data: SetLocalFallbackRequest) => Promise<AuthenticationSettings>;
};

export function createSettingsContract(client: AdminApiClient): SettingsContract {
  const alerts = '/api/admin/identity-health/alerts';
  return {
    getHealthAlerts: () => client.get<HealthHistory>(alerts),
    acknowledgeHealthAlert: (id, threshold) => client.post<void>(`${alerts}/${id}/acknowledge`, { threshold }),
    getHealthNotifications: () => client.get<HealthPreferences>(`${alerts}/notifications`),
    saveHealthNotifications: input => client.put<HealthPreferences>(`${alerts}/notifications`, input, {
      action: 'Save health notifications',
      effect: `Send selected health notices to ${input.recipients.length} email administrators. Recovery notices will be ${input.recovery ? 'enabled' : 'disabled'}.`,
    }),
    getMailHistory: (status, page) => client.get<MailHistory>('/api/admin/email-settings/deliveries', { status, page }),
    retryMail: (id, failures) => client.post<void>(`/api/admin/email-settings/deliveries/${id}/retry`, { failures }, undefined,
      { action: 'Retry delivery', effect: `Queue another attempt to deliver email ${id} to its original recipient.` }),
    getMailVersions: kind => client.get<MailVersionInfo[]>(`/api/admin/email-settings/templates/${kind}/versions`),
    getMailVersion: (kind, number) => client.get<MailDraft>(`/api/admin/email-settings/templates/${kind}/versions/${number}`),
    restoreMailVersion: (kind, number, currentRevision) => client.post<MailTemplateView>(
      `/api/admin/email-settings/templates/${kind}/versions/${number}/restore`, { currentRevision }, undefined,
      { action: 'Restore template', effect: `Use version ${number} of the ${kind} template for future notifications.` }),
    getMailTemplates: () => client.get<MailTemplateView[]>('/api/admin/email-settings/templates'),
    previewMailTemplate: draft => client.post<MailContent>('/api/admin/email-settings/templates/preview', draft),
    saveMailTemplate: draft => client.put<MailTemplateView>('/api/admin/email-settings/templates', draft,
      { action: 'Publish template', effect: `Use the edited ${draft.kind} template for future notifications.` }),
    testMailTemplate: (revision, recipient, template) => client.post<void>('/api/admin/email-settings/test', { revision, recipient, template }, undefined,
      { action: 'Send test email', effect: `Send a test of the ${template.kind} template to ${recipient} without publishing it.` }),
    getEmailSettings: () => client.get<EmailSettings>('/api/admin/email-settings'),
    saveEmailSettings: (settings, password) => client.put<EmailSettings>('/api/admin/email-settings', { settings, password }, {
      action: 'Save email settings',
      effect: `Save the SMTP relay, reviewer addresses and email links. Delivery will be ${settings.enabled ? 'enabled' : 'paused'}.`,
    }),
    sendTestEmail: (revision, recipient) => client.post<void>('/api/admin/email-settings/test', { revision, recipient }, undefined,
      { action: 'Send test email', effect: `Send a test email to ${recipient} using the saved relay settings.` }),
    getIdentityHealth: (credentialPage, grantPage, credentialStatus) =>
      client.get<IdentityHealthReport>('/api/admin/identity-health', { credentialPage, grantPage, credentialStatus }),
    getAuthenticationSettings: () => client.get<AuthenticationSettings>('/api/admin/authentication-settings'),
    getAuthenticationProviders: () => client.get<AuthenticationProvider[]>('/api/admin/authentication-settings/providers'),
    setDefaultProvider: (data) => client.put<AuthenticationSettings>('/api/admin/authentication-settings/default-provider', data),
    setLocalFallback: (data) => client.put<AuthenticationSettings>('/api/admin/authentication-settings/local-fallback', data),
  };
}
