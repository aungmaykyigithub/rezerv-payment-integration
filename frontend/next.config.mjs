const backend = process.env.REZERV_API_URL || "http://127.0.0.1:5180";
export default {
  experimental: { cpus: 1 },
  async rewrites() {
    return [
      "/api/customers",
      "/api/products",
      "/api/customers/:id/cards",
      "/api/checkout",
      "/api/transactions/:invoice",
      "/api/transactions/:invoice/inquiry",
    ].map((source) => ({ source, destination: backend + source }));
  },
  async headers() {
    return [
      {
        source: "/:path*",
        headers: [
          { key: "Referrer-Policy", value: "no-referrer" },
          { key: "X-Content-Type-Options", value: "nosniff" },
        ],
      },
    ];
  },
};
