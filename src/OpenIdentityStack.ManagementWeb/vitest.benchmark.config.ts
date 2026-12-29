import react from '@vitejs/plugin-react';
import path from 'node:path';
import { defineConfig } from 'vitest/config';

export default defineConfig({
  plugins: [react()],
  test: {
    globals: true,
    environment: 'jsdom',
    setupFiles: './src/test/setup.ts',
    include: ['benchmarks/**/*.bench.{ts,tsx}'],
    testTimeout: 120000,
    reporters: ['verbose'],
  },
  resolve: {
    dedupe: ['react', 'react-dom'],
    alias: {
      react: path.resolve(import.meta.dirname, './node_modules/react'),
      'react-dom': path.resolve(import.meta.dirname, './node_modules/react-dom'),
      '@': path.resolve(import.meta.dirname, './src'),
      '@openidentitystack/admin-api-client': path.resolve(
        import.meta.dirname,
        '../frontend-packages/admin-api-client/src/index.ts'
      ),
      '@openidentitystack/client': path.resolve(
        import.meta.dirname,
        '../frontend-packages/integrations/client/index.ts'
      ),
      '@openidentitystack/react': path.resolve(
        import.meta.dirname,
        '../frontend-packages/integrations/react/index.ts'
      ),
    },
  },
});
