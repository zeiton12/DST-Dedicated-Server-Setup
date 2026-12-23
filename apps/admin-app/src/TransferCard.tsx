import { useEffect, useRef } from "react";
import LocalTransferUI from "../../shared/transfer-ui.js";
import "../../shared/transfer-ui.css";

export type TransferActivity = {
  id: string;
  fileName: string;
  size: number;
  bytes: number;
  status: "offered" | "accepted" | "connecting" | "transferring" | "complete" | "failed" | "cancelled" | "queued";
  direction: "in" | "out";
  startedAt?: number;
  error?: string;
  peer?: { name?: string; ip?: string };
};

type TransferListHandle = { sync(activities: TransferActivity[]): void; clear(): void };

export function TransferCard({ activity, className = "" }: { activity: TransferActivity | null; className?: string }) {
  const hostRef = useRef<HTMLDivElement>(null);
  const listRef = useRef<TransferListHandle | null>(null);

  useEffect(() => {
    if (!hostRef.current) return;
    const list = LocalTransferUI.createTransferList(hostRef.current, { selfLabel: "This PC", emptyText: "" }) as unknown as TransferListHandle;
    listRef.current = list;
    return () => {
      list.clear();
      listRef.current = null;
    };
  }, []);

  useEffect(() => {
    const list = listRef.current;
    if (!list) return;
    if (activity) list.sync([activity]);
    else list.sync([]);
  }, [activity]);

  return <div className={`transfer-host ${className}`.trim()}><div ref={hostRef} /></div>;
}
