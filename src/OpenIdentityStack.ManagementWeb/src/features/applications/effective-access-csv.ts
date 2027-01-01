import type { EffectiveAccessReport } from '@openidentitystack/admin-api-client';

function cell(value?: string | null) {
  const text = value ?? '';
  const prefix = /^\s*[=+@\-＝＋＠－]|^[\t\r\n]/u.test(text) ? "'" : '';
  return '"' + prefix + text.replaceAll('"', '""') + '"';
}

export function effectiveAccessCsv(report: EffectiveAccessReport) {
  if (report.blocker || report.items.length !== report.totalCount || report.items.some(item => !item.paths.length)) {
    throw new Error('Incomplete report. Refresh the inventory.');
  }
  const lines = ['Evaluated UTC,Resource ID,Permission,Application ID,Client ID,Grant ID,Type,Principal ID,Name,Source,Role ID,Role,Group ID,Group,Mapping ID,Directory,Directory group ID,Expires UTC'];
  for (const item of report.items) {
    for (const path of item.paths) {
      lines.push([report.evaluatedAt, report.resourceId, report.permission, item.applicationId, item.clientId,
        item.grantId, item.principalType, item.principalId, item.displayName, path.source, path.roleId, path.role,
        path.groupId, path.group, path.mappingId, path.directory, path.directoryGroupId, path.expiresAt].map(cell).join(','));
    }
  }
  return lines.join('\r\n') + '\r\n';
}

export function downloadEffectiveAccess(csv: string) {
  const link = document.createElement('a');
  link.href = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
  link.download = 'effective-access.csv';
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 1000);
}
