import { useEffect, useRef } from "react";
import { HubConnectionState } from "@microsoft/signalr";
import { usePresenceStore, getCollaborationHub } from "@/lib/collaboration";
import { useAuth } from "@/stores/auth";
import { toast } from "sonner";
import { WifiOff, Loader2, RefreshCw } from "lucide-react";
import { Button } from "@/components/ui/button";
import { useTranslation } from "react-i18next";

export function ConnectionBanner() {
  const { t } = useTranslation(["common"]);
  const connectionState = usePresenceStore((state) => state.connectionState);
  const user = useAuth((state) => state.user);
  const prevRef = useRef(connectionState);

  useEffect(() => {
    const prev = prevRef.current;
    prevRef.current = connectionState;
    // Detect reconnection transition. 恢復通知走 toast（不佔版面、不推擠內容），
    // 中斷／離線的持續狀態仍由下方的 flow 橫幅承擔。
    if (
      user &&
      (prev === HubConnectionState.Reconnecting || prev === HubConnectionState.Disconnected) &&
      connectionState === HubConnectionState.Connected
    ) {
      toast.success(t("common:connection.restored"));
    }
  }, [connectionState, user, t]);

  if (!user) return null;

  if (connectionState === HubConnectionState.Reconnecting) {
    return (
      <div
        role="status"
        aria-live="polite"
        className="w-full bg-amber-500/15 border-b border-amber-500/30 text-amber-700 dark:text-amber-400 px-4 py-1.5 text-xs font-medium flex items-center justify-center gap-2 animate-in slide-in-from-top duration-200"
      >
        <Loader2 className="h-3.5 w-3.5 animate-spin shrink-0" />
        <span>{t("common:connection.reconnecting")}</span>
      </div>
    );
  }

  if (connectionState === HubConnectionState.Disconnected) {
    return (
      <div
        role="alert"
        className="w-full bg-destructive/10 border-b border-destructive/20 text-destructive px-4 py-1.5 text-xs font-medium flex items-center justify-center gap-2.5 animate-in slide-in-from-top duration-200"
      >
        <WifiOff className="h-3.5 w-3.5 shrink-0" />
        <span>{t("common:connection.offline")}</span>
        <Button
          size="sm"
          variant="outline"
          className="h-5 px-2 text-[11px] border-destructive/30 text-destructive hover:bg-destructive/10 gap-1 rounded"
          onClick={() => {
            getCollaborationHub().catch(() => {});
          }}
        >
          <RefreshCw className="h-2.5 w-2.5" />
          {t("common:connection.retry.action")}
        </Button>
      </div>
    );
  }

  return null;
}
