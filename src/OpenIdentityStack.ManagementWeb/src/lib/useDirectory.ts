import { useState } from 'react';
import { useLocation, useNavigate, type LinkProps } from 'react-router';

export function useDirectory() {
  const { pathname, state } = useLocation();
  const navigate = useNavigate();
  const saved = state?.directory;
  const [search, setSearch] = useState<string>(saved?.search ?? '');
  const [status, setStatus] = useState<string>(saved?.status ?? 'All');
  const [profile, setProfile] = useState<string>(saved?.profile ?? 'All');
  const [page, setPage] = useState<number>(saved?.page ?? 1);
  const [pageSize, setPageSize] = useState<number>(saved?.pageSize ?? 25);

  function rowLink({ id }: { id: string }, tab?: string): LinkProps {
    const to = `${pathname.replace(/\/$/, '')}/${id}${tab ? '?tab=' + tab : ''}`;
    return {
      to,
      async onClick(event) {
        if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        const context = { directory: { page, pageSize, search, status, profile, rowId: id } };
        await navigate(pathname, { replace: true, state: context });
        await navigate(to, { state: context });
      },
    };
  }

  return {
    search, setSearch, status, setStatus, profile, setProfile, page, setPage, pageSize,
    changePageSize(size: number) { setPageSize(size); setPage(1); },
    focusRowKey: saved?.rowId, rowLink,
  };
}
