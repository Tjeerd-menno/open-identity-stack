import { api } from './api';
import type { Role } from '@openidentitystack/admin-api-client';

export function roleLabel({ displayName, name }: Pick<Role, 'displayName' | 'name'>) {
  return name && name !== displayName ? `${displayName} (${name})` : displayName;
}

const PAGE_SIZE = 100;
const MAX_CONCURRENT_PAGES = 6;

export async function getAllRoles() {
  const firstPage = await api.roles.getRoles({ page: 1, pageSize: PAGE_SIZE });
  if (firstPage.totalPages <= 1) {
    return [...firstPage.items];
  }

  const remainingPages = firstPage.totalPages - 1;
  const pageItems = new Array<typeof firstPage.items>(remainingPages);
  let nextPage = 2;

  const fetchRemaining = async () => {
    while (nextPage <= firstPage.totalPages) {
      const page = nextPage++;
      const response = await api.roles.getRoles({ page, pageSize: PAGE_SIZE });
      pageItems[page - 2] = response.items;
    }
  };

  const workerCount = Math.min(MAX_CONCURRENT_PAGES, remainingPages);
  await Promise.all(Array.from({ length: workerCount }, fetchRemaining));

  const roles = [...firstPage.items];
  for (const items of pageItems) {
    roles.push(...items);
  }
  return roles;
}
