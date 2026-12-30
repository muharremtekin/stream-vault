This is a [Next.js](https://nextjs.org) project bootstrapped with [`create-next-app`](https://nextjs.org/docs/app/api-reference/cli/create-next-app).

## Getting Started

You need Node.js 24, the version in the `Dockerfile` (Node.js 22 from 22.13 also works), and the API gateway on `http://localhost:8081`. The main [README](../README.md) explains how to start the backend with Docker Compose.

Compose also starts this app on port 3001. Stop that container first, then run the development server:

```bash
docker compose stop web   # in the repository root
npm ci
npm run dev
```

Open [http://localhost:3001](http://localhost:3001) with your browser to see the result. Use this address and port: by default the gateway accepts browser requests from no other.

To use another gateway address, copy `.env.local.example` to `.env.local` and change it there.

You can start editing the page by modifying `src/app/page.tsx`. The page auto-updates as you edit the file.

Other commands:

```bash
npm test          # unit tests
npm run lint
npm run build     # production build
```

This project uses [`next/font`](https://nextjs.org/docs/app/building-your-application/optimizing/fonts) to automatically optimize and load [Geist](https://vercel.com/font), a new font family for Vercel.

## Learn More

To learn more about Next.js, take a look at the following resources:

- [Next.js Documentation](https://nextjs.org/docs) - learn about Next.js features and API.
- [Learn Next.js](https://nextjs.org/learn) - an interactive Next.js tutorial.

You can check out [the Next.js GitHub repository](https://github.com/vercel/next.js) - your feedback and contributions are welcome!

## Deploy on Vercel

The easiest way to deploy your Next.js app is to use the [Vercel Platform](https://vercel.com/new?utm_medium=default-template&filter=next.js&utm_source=create-next-app&utm_campaign=create-next-app-readme) from the creators of Next.js.

Check out our [Next.js deployment documentation](https://nextjs.org/docs/app/building-your-application/deploying) for more details.
