import { useLocation, useSearchParams } from 'react-router';

// Keep the section in navigation so a fresh sign-in can return here.
export function useSectionTab(first: string, ...others: string[]) {
  const [params, setParams] = useSearchParams();
  const { state } = useLocation();
  const tab = params.get('tab');
  return {
    value: tab && others.includes(tab) ? tab : first,
    onChange: (next: string | null) => {
      const updated = new URLSearchParams(params);
      if (!next || next === first) updated.delete('tab');
      else updated.set('tab', next);
      setParams(updated, { replace: true, state });
    },
  };
}
