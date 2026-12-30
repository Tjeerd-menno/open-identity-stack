import './mantine-styles';
import '@mantine/notifications/styles.css';
import './styles.css';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { createBrowserRouter, RouterProvider } from 'react-router';
import { ManagementThemeProvider } from '@/components/ThemeProvider';
import { AuthProvider } from '@/lib/auth';
import { AppRoutes } from '@/routes/AppRoutes';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: { retry: 1, refetchOnWindowFocus: false, staleTime: 15_000 },
  },
});

const rootElement = document.getElementById('root');
if (!rootElement) {
  throw new Error('Root element was not found');
}

const router = createBrowserRouter([{
  path: '*',
  element: <ManagementThemeProvider><AuthProvider><AppRoutes /></AuthProvider></ManagementThemeProvider>,
}]);

createRoot(rootElement).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>
  </StrictMode>
);
