"use client";

import { useEffect, useRef, useState } from "react";
import {
  ArrowRight,
  ChevronDown,
  CreditCard,
  Dumbbell,
  LoaderCircle,
  LockKeyhole,
  ShieldCheck,
  UserRound,
} from "lucide-react";
import {
  amount,
  api,
  ApiError,
  current,
  fullName,
  message,
  paymentType,
  storageKey,
} from "./data";
import type {
  Attempt,
  Card,
  Customer,
  Product,
  Selection,
  Start,
} from "./data";

function Pass({ product }: { product: Product }) {
  return (
    <div className={"ticket pass" + product.id}>
      <svg
        className="art"
        viewBox="0 0 360 146"
        preserveAspectRatio="xMidYMid slice"
        aria-hidden="true"
      >
        <defs>
          <linearGradient id="metal" x1="0" y1="0" x2="0" y2="1">
            <stop stopColor="white" />
            <stop offset=".22" stopColor="#eafff3" />
            <stop offset=".72" stopColor="#68eaa2" />
            <stop offset="1" stopColor="#007746" />
          </linearGradient>
          <linearGradient id="vinyl" x2=".9" y2="1">
            <stop stopColor="#f4fff8" />
            <stop offset=".42" stopColor="#bfffce" />
            <stop offset="1" stopColor="#19bd79" />
          </linearGradient>
          <g id="plate">
            <rect x="0" y="-37" width="21" height="74" rx="8" fill="#06463c" />
            <rect
              x="4"
              y="-38"
              width="17"
              height="72"
              rx="7"
              fill="url(#vinyl)"
            />
            <path
              d="M6 -28q0 -8 8 -8"
              stroke="white"
              strokeWidth="2"
              fill="none"
            />
            <rect x="21" y="-26" width="15" height="52" rx="6" fill="#006047" />
            <rect
              x="24"
              y="-27"
              width="13"
              height="50"
              rx="6"
              fill="url(#vinyl)"
            />
          </g>
        </defs>
        {Array.from({ length: 17 }, (_, i) => (
          <ellipse
            key={i}
            cx="300"
            cy="90"
            rx={66 + i * 6}
            ry={48 + i * 6}
            transform="rotate(-36 300 90)"
            stroke="white"
            opacity=".16"
            fill="none"
          />
        ))}
        <g transform="translate(274 73) rotate(-34)">
          <rect
            x="-69"
            y="-8"
            width="138"
            height="16"
            rx="5"
            fill="url(#metal)"
          />
          <use href="#plate" x="24" />
          <use href="#plate" x="24" transform="scale(-1 1)" />
        </g>
        <path
          fill="#083133"
          d="M214 22l2 8 8 2-8 2-2 8-2-8-8-2 8-2zm116 59 2 6 6 2-6 2-2 6-2-6-6-2 6-2z"
        />
      </svg>
      <span className="ticket-label">REZERV &nbsp;/&nbsp; FITNESS</span>
      <strong>{product.name}</strong>
      <span className="ticket-tag">{paymentType(product)}</span>
    </div>
  );
}

export default function Checkout() {
  const [customers, setCustomers] = useState<Customer[]>([]);
  const [products, setProducts] = useState<Product[]>([]);
  const [choice, select] = useState<Selection>({
    customerId: 0,
    productId: 0,
    customerCardId: null,
  });
  const [cards, setCards] = useState<Card[]>([]);
  const [loadedFor, loaded] = useState(0);
  const [reload, refresh] = useState(0);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const freshKey = useRef("");
  const customer = customers.find((c) => c.id === choice.customerId);
  const product = products.find((p) => p.id === choice.productId);
  const ready = !!customer && !!product && loadedFor === choice.customerId;
  const saved = choice.customerCardId !== null;
  const recurring = product?.paymentType === "Recurring";

  useEffect(() => {
    const abort = new AbortController();
    const onReturn = (e: PageTransitionEvent) => {
      if (e.persisted) window.location.reload();
    };
    window.addEventListener("pageshow", onReturn);
    const opts = { signal: abort.signal };
    Promise.all([
      api<Customer[]>("customers", opts),
      api<Product[]>("products", opts),
    ])
      .then(([cs, ps]) => {
        if (!cs.length || !ps.length)
          throw new ApiError(404, "No customers or products available.");
        const query = new URLSearchParams(location.search);
        const prev = current();
        freshKey.current = crypto.randomUUID();
        const c = Number(query.get("customerId")) || prev?.customerId;
        const p = Number(query.get("productId")) || prev?.productId;
        setCustomers(cs);
        setProducts(ps);
        select({
          customerId: cs.find((x) => x.id === c)?.id ?? cs[0].id,
          productId: ps.find((x) => x.id === p)?.id ?? ps[0].id,
          customerCardId:
            prev?.customerId === c && prev?.productId === p
              ? (prev?.customerCardId ?? null)
              : null,
        });
      })
      .catch((e) => {
        if (!abort.signal.aborted) setError(message(e));
      });
    return () => {
      abort.abort();
      window.removeEventListener("pageshow", onReturn);
    };
  }, [reload]);

  useEffect(() => {
    const id = choice.customerId;
    if (!id) return;
    const abort = new AbortController();
    loaded(0);
    setCards([]);
    api<Card[]>("customers/" + id + "/cards", { signal: abort.signal })
      .then((list) => {
        if (abort.signal.aborted) return;
        setCards(list);
        loaded(id);
        select((old) =>
          list.some((x) => x.id === old.customerCardId)
            ? old
            : { ...old, customerCardId: null },
        );
      })
      .catch((e) => {
        if (!abort.signal.aborted) setError(message(e));
      });
    return () => abort.abort();
  }, [choice.customerId, reload]);

  function change(patch: Partial<Selection>) {
    setError("");
    select((old) => ({ ...old, ...patch }));
  }

  async function pay() {
    if (sending.current || !ready) return;
    sending.current = true;
    setBusy(true);
    setError("");
    try {
      const last = current();
      const same =
        last &&
        last.customerId === choice.customerId &&
        last.productId === choice.productId &&
        last.customerCardId === choice.customerCardId;
      const attempt: Attempt = same
        ? last
        : { ...choice, key: freshKey.current };
      sessionStorage.setItem(storageKey, JSON.stringify(attempt));
      freshKey.current = crypto.randomUUID();
      const request: RequestInit = {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "Idempotency-Key": attempt.key,
        },
        body: JSON.stringify(choice),
      };
      // Replay once with the identical key and body if the proxy lost the reply.
      // The API returns the reserved invoice or reports checkout in progress.
      const response = await api<Start>("checkout", request).catch(async (err) => {
        if (!(err instanceof ApiError ? err.missingResponse : err instanceof TypeError))
          throw err;
        await new Promise((resolve) => setTimeout(resolve, 1000));
        return api<Start>("checkout", request);
      });
      sessionStorage.setItem(
        storageKey,
        JSON.stringify({ ...attempt, invoiceNo: response.invoiceNo }),
      );
      if (response.redirectUrl) {
        const url = new URL(response.redirectUrl);
        if (url.protocol !== "https:")
          throw new ApiError(502, "Invalid payment redirect.");
        location.assign(url.href);
      } else
        location.assign(
          "/result?invoiceNo=" + encodeURIComponent(response.invoiceNo),
        );
    } catch (e) {
      setError(
        e instanceof TypeError || (e instanceof ApiError && e.missingResponse)
          ? "Payment status is unknown. Check your transaction before starting another payment."
          : message(e),
      );
      setBusy(false);
      sending.current = false;
    }
  }

  return (
    <>
      <div className="intro">
        <h1>Checkout</h1>
        <p>Review your details and choose how to pay.</p>
      </div>
      <div className="checkout-grid">
        <section className="panel fields">
          <h2>Purchase details</h2>
          <fieldset disabled={busy}>
            <label htmlFor="customer">Customer</label>
            <div className="selectbox">
              <UserRound />
              <select
                id="customer"
                value={choice.customerId}
                onChange={(e) =>
                  change({ customerId: +e.target.value, customerCardId: null })
                }
              >
                {!customer && <option value={0}>Select customer</option>}
                {customers.map((c) => (
                  <option value={c.id} key={c.id}>
                    {fullName(c)} · {c.email}
                  </option>
                ))}
              </select>
              <ChevronDown />
            </div>
            <label htmlFor="product">Product</label>
            <div className="selectbox">
              <Dumbbell />
              <select
                id="product"
                value={choice.productId}
                onChange={(e) => change({ productId: +e.target.value })}
              >
                {!product && <option value={0}>Select product</option>}
                {products.map((p) => (
                  <option value={p.id} key={p.id}>
                    {p.name}
                  </option>
                ))}
              </select>
              <ChevronDown />
            </div>
          </fieldset>
          <div className="divider" />
          <h2>Payment method</h2>
          <fieldset
            disabled={busy || !ready}
            aria-label="Payment method"
            className="mt-4 grid gap-3"
          >
            {cards.map((card) => (
              <label key={card.id} className="method">
                <input
                  type="radio"
                  name="method"
                  checked={choice.customerCardId === card.id}
                  onChange={() => change({ customerCardId: card.id })}
                />
                <strong>{card.maskedCardNo}</strong>
                <CreditCard className="ml-auto" />
              </label>
            ))}
            <label className="method">
              <input
                type="radio"
                name="method"
                checked={!saved}
                onChange={() => change({ customerCardId: null })}
              />
              <span>
                <strong>
                  {recurring
                    ? "Pay with a new card"
                    : "Pay with a new payment method"}
                </strong>
                <small>
                  {recurring
                    ? "Card only · Select Save Card on 2C2P to use it again."
                    : "Choose from available payment options on 2C2P."}
                </small>
              </span>
              <CreditCard className="ml-auto shrink-0" />
            </label>
          </fieldset>
          <div className="notice flex gap-3">
            <ShieldCheck size={19} className="shrink-0" />
            <span>
              {saved
                ? "Your bank may ask you to verify this payment."
                : "You’ll be redirected to 2C2P to complete your payment."}
            </span>
          </div>
        </section>
        <aside className="panel summary" aria-live="polite">
          <h2>Order summary</h2>
          {product ? (
            <Pass product={product} />
          ) : (
            <div className="ticket animate-pulse" />
          )}
          <dl>
            <div>
              <dt>Customer</dt>
              <dd>{customer ? fullName(customer) : "—"}</dd>
            </div>
            <div>
              <dt>Payment type</dt>
              <dd>{product ? paymentType(product) : "—"}</dd>
            </div>
            <div className="total">
              <dt>Total due</dt>
              <dd>
                {product && (
                  <>
                    <small>{product.currency}</small> {amount(product.price)}
                  </>
                )}
              </dd>
            </div>
          </dl>
          {error && (
            <div className="alert" role="alert">
              {error}{" "}
              {!ready && (
                <button
                  onClick={() => {
                    setError("");
                    refresh((n) => n + 1);
                  }}
                >
                  Reload
                </button>
              )}
            </div>
          )}
          <button className="primary" disabled={busy || !ready} onClick={pay}>
            {busy ? (
              <>
                <LoaderCircle className="animate-spin" />
                Processing…
              </>
            ) : (
              <>
                <LockKeyhole size={17} />
                Checkout
                <ArrowRight size={19} />
              </>
            )}
          </button>
          <p className="powered">
            Payments powered by <b>2C2P</b>
          </p>
        </aside>
      </div>
    </>
  );
}
