import { fileURLToPath, URL } from 'node:url';

import { defineConfig } from 'vite';
import plugin from '@vitejs/plugin-react';
import fs from 'fs';
import path from 'path';
import child_process from 'child_process';
import { env } from 'process';

const disableHttpsCerts =
    env.VITE_DISABLE_HTTPS_CERTS === '1' ||
    env.VITE_DISABLE_HTTPS_CERTS === 'true' ||
    env.CI === 'true';

const baseFolder =
    env.APPDATA !== undefined && env.APPDATA !== ''
        ? `${env.APPDATA}/ASP.NET/https`
        : `${env.HOME}/.aspnet/https`;

const certificateName = "nuravencorpllm.client";
const certFilePath = path.join(baseFolder, `${certificateName}.pem`);
const keyFilePath = path.join(baseFolder, `${certificateName}.key`);

if (!fs.existsSync(baseFolder)) {
    fs.mkdirSync(baseFolder, { recursive: true });
}

if (!disableHttpsCerts && (!fs.existsSync(certFilePath) || !fs.existsSync(keyFilePath))) {
    if (0 !== child_process.spawnSync('dotnet', [
        'dev-certs',
        'https',
        '--export-path',
        certFilePath,
        '--format',
        'Pem',
        '--no-password',
    ], { stdio: 'inherit', }).status) {
        throw new Error("Could not create certificate.");
    }
}

const target = env.ASPNETCORE_HTTPS_PORT ? `https://localhost:${env.ASPNETCORE_HTTPS_PORT}` :
    env.ASPNETCORE_URLS ? env.ASPNETCORE_URLS.split(';')[0] : 'https://localhost:7229';

// https://vitejs.dev/config/
export default defineConfig({
    plugins: [plugin()],
    resolve: {
        alias: {
            '@': fileURLToPath(new URL('./src', import.meta.url)),
            '@frontend': fileURLToPath(new URL('../frontend/src', import.meta.url)),
            react: fileURLToPath(new URL('./node_modules/react', import.meta.url)),
            'react/jsx-runtime': fileURLToPath(new URL('./node_modules/react/jsx-runtime.js', import.meta.url)),
            'react/jsx-dev-runtime': fileURLToPath(new URL('./node_modules/react/jsx-dev-runtime.js', import.meta.url)),
            'react-dom': fileURLToPath(new URL('./node_modules/react-dom', import.meta.url)),
            'react-router-dom': fileURLToPath(new URL('./node_modules/react-router-dom', import.meta.url)),
            '@tanstack/react-query': fileURLToPath(new URL('./node_modules/@tanstack/react-query', import.meta.url)),
            axios: fileURLToPath(new URL('./node_modules/axios', import.meta.url)),
            'date-fns': fileURLToPath(new URL('./node_modules/date-fns', import.meta.url)),
            'react-hot-toast': fileURLToPath(new URL('./node_modules/react-hot-toast', import.meta.url)),
            zustand: fileURLToPath(new URL('./node_modules/zustand', import.meta.url)),
            recharts: fileURLToPath(new URL('./node_modules/recharts', import.meta.url)),
            'framer-motion': fileURLToPath(new URL('./node_modules/framer-motion', import.meta.url)),
            'react-icons': fileURLToPath(new URL('./node_modules/react-icons', import.meta.url)),
            '@microsoft/signalr': fileURLToPath(new URL('./node_modules/@microsoft/signalr', import.meta.url))
        }
    },
    server: {
        proxy: {
            '^/api': {
                target,
                secure: false,
                changeOrigin: true
            },
            '^/agent': {
                target,
                secure: false,
                changeOrigin: true
            },
            '^/hubs': {
                target,
                secure: false,
                changeOrigin: true,
                ws: true
            },
            '^/weatherforecast': {
                target,
                secure: false
            }
        },
        port: parseInt(env.DEV_SERVER_PORT || '54923'),
        https: disableHttpsCerts ? undefined : {
            key: fs.readFileSync(keyFilePath),
            cert: fs.readFileSync(certFilePath),
        }
    }
})
