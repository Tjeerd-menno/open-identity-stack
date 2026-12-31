import './mantine-styles';
import '@mantine/notifications/styles.css';
import './styles.css';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { Button, Center, MantineProvider } from '@mantine/core';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { createBrowserRouter, RouterProvider } from 'react-router';
import { ManagementThemeProvider } from '@/components/ThemeProvider';
import { CenteredState } from '@/components/primitives';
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
  // Notifications can contain links and need the router context.
  element: <ManagementThemeProvider><AuthProvider><AppRoutes /></AuthProvider></ManagementThemeProvider>,
  errorElement: (
    <MantineProvider defaultColorScheme="auto">
      <Center component="main" mih="100vh" p="md">
        <CenteredState title="Couldn’t open this page" text="Reload the page to try again."
          actions={<Button onClick={() => window.location.reload()}>Reload page</Button>} />
      </Center>
    </MantineProvider>
  ),
}]);

createRoot(rootElement).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>
  </StrictMode>
);
