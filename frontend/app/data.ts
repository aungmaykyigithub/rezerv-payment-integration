export type Customer = {
  id: number;
  firstName: string;
  lastName: string;
  email: string;
};
export type Product = {
  id: number;
  name: string;
  price: number;
  currency: string;
  description: string;
  paymentType: "Recurring" | "OneTime";
};
export type Card = { id: number; maskedCardNo: string };
export type Payment = {
  invoiceNo: string;
  status: "Succeeded" | "Failed" | "Pending";
};
export type Start = Payment & { redirectUrl: string | null };
export type Details = Payment & {
  customerId: number;
  productId: number;
  productName: string;
  amount: number;
  currency: string;
  paymentChannel: string | null;
  maskedCardNo: string | null;
  respDesc: string | null;
};
export type Selection = {
  customerId: number;
  productId: number;
  customerCardId: number | null;
};
export type Attempt = Selection & { key: string; invoiceNo?: string };
export const storageKey = "rezerv.current.v1";
export const amount = (value: number) => value.toFixed(2);
export const paymentType = (p: Product) =>
  p.paymentType === "OneTime" ? "One-time" : "Recurring";
export const fullName = (c: Customer) => c.firstName + " " + c.lastName;
export function current(): Attempt | null {
  try {
    return JSON.parse(sessionStorage.getItem(storageKey) || "null");
  } catch {
    return null;
  }
}
export class ApiError extends Error {
  constructor(
    public status: number,
    message: string,
    public missingResponse = false,
  ) {
    super(message);
  }
}
export async function api<T>(url: string, init: RequestInit = {}): Promise<T> {
  const res = await fetch("/api/" + url, { cache: "no-store", ...init });
  if (!res.ok) {
    const data = await res.json().catch(() => null);
    throw new ApiError(
      res.status,
      data?.title || "Unable to reach the checkout service.",
      res.status >= 500 && !data?.title,
    );
  }
  return res.json();
}
export const message = (err: unknown) =>
  err instanceof ApiError
    ? err.message
    : "Connection interrupted. Please try again.";
