"use client";

import { useState, useEffect } from "react";
import { ArrowLeft, Check, LoaderCircle, X, RefreshCw } from "lucide-react";
import {
  api,
  current,
  storageKey,
  amount,
  message,
  type Details,
} from "../data";

export default function Result() {
  const [data, setData] = useState<Details | null>(null);
  const [error, setError] = useState("");
  const [again, setAgain] = useState(0);
  const [waiting, setWaiting] = useState(false);
  useEffect(() => {
    const last = current();
    const invoice =
      new URLSearchParams(location.search).get("invoiceNo") || last?.invoiceNo;
    if (!invoice || !/^INV[a-zA-Z0-9-]{1,47}$/.test(invoice)) {
      setError(
        "No valid invoice was returned. Check your checkout before starting another payment.",
      );
      return;
    }
    const path = "transactions/" + encodeURIComponent(invoice);
    let timer: ReturnType<typeof setTimeout>;
    let count = 0;
    const abort = new AbortController();
    const { signal } = abort;
    async function poll() {
      try {
        let next = await api<Details>(path, { signal });
        const savedReturn =
          last?.invoiceNo === invoice && last?.customerCardId && count === 0;
        if (savedReturn || (next.status === "Pending" && count % 5 === 0)) {
          try {
            next = await api<Details>(path + "/inquiry", {
              method: "POST",
              signal,
            });
          } catch (e) {
            if (signal.aborted) return;
            if (next.status === "Pending") setWaiting(true);
          }
        }
        if (signal.aborted) return;
        setData(next);
        setError("");
        if (next.status === "Pending") {
          count++;
          if (count > 4) setWaiting(true);
          timer = setTimeout(poll, 3000);
        } else if (current()?.invoiceNo === invoice) {
          sessionStorage.removeItem(storageKey);
        }
      } catch (e) {
        if (!signal.aborted) setError(message(e));
      }
    }
    poll();
    return () => {
      abort.abort();
      clearTimeout(timer);
    };
  }, [again]);
  const paid = data?.status === "Succeeded",
    failed = data?.status === "Failed";
  const done = paid || failed;
  const back = data
    ? "/?customerId=" + data.customerId + "&productId=" + data.productId
    : "/";
  return (
    <section className="panel result">
      <div
        className={
          "status-icon " + (paid ? "paid" : failed || error ? "failed" : "")
        }
      >
        {paid ? (
          <Check />
        ) : failed || error ? (
          <X />
        ) : (
          <LoaderCircle className="animate-spin" />
        )}
      </div>
      <h1>
        {paid
          ? "Payment succeeded"
          : failed
            ? "Payment failed"
            : error
              ? "Unable to check payment"
              : "Processing payment"}
      </h1>
      <p role="status">
        {error ||
          (paid
            ? "Your payment has been confirmed."
            : failed
              ? data?.respDesc || "The payment was declined."
              : waiting
                ? "Still waiting for confirmation. Please don’t pay again."
                : "We’re checking your payment with 2C2P.")}
      </p>
      {data && (
        <dl>
          <div>
            <dt>Product</dt>
            <dd>{data.productName}</dd>
          </div>
          <div>
            <dt>Amount</dt>
            <dd>
              {data.currency} {amount(data.amount)}
            </dd>
          </div>
          <div>
            <dt>Invoice</dt>
            <dd className="invoice">{data.invoiceNo}</dd>
          </div>
          {data.paymentChannel && (
            <div>
              <dt>Payment method</dt>
              <dd>{data.paymentChannel}</dd>
            </div>
          )}
          {data.maskedCardNo && (
            <div>
              <dt>Account</dt>
              <dd>{data.maskedCardNo}</dd>
            </div>
          )}
        </dl>
      )}
      {error && (
        <button
          className="primary"
          onClick={() => {
            setError("");
            setAgain((n) => n + 1);
          }}
        >
          <RefreshCw size={17} />
          Check again
        </button>
      )}
      {(done || error) && (
        <a href={back} className={done ? "primary" : "back"}>
          <ArrowLeft size={18} />
          {failed ? "Go back" : "Back to checkout"}
        </a>
      )}
    </section>
  );
}
