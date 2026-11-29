import {
  HubConnection,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from "@microsoft/signalr";
import {
  createContext,
  createElement,
  useContext,
  useEffect,
  useState,
  type ReactNode,
} from "react";

import { useAuth } from "@/features/auth/AuthProvider";

export type QueueHubContextValue = {
  /** Live hub connection when authenticated with an active clinic; otherwise null. */
  connection: HubConnection | null;
};

const QueueHubContext = createContext<QueueHubContextValue>({
  connection: null,
});

async function stopHub(hub: HubConnection | null): Promise<void> {
  if (!hub) {
    return;
  }
  try {
    if (hub.state !== HubConnectionState.Disconnected) {
      await hub.stop();
    }
  } catch {
    // Best-effort teardown — session is already gone.
  }
}

/**
 * Owns the queue SignalR connection for the session.
 * Connects only when AuthProvider has a user + active clinic; stops on logout / 401
 * (auth clear) or when the active clinic is cleared. Cookies via withCredentials
 * (backend JwtBearer OnMessageReceived reads the access cookie for /hubs).
 */
export function QueueHubProvider({ children }: { children: ReactNode }) {
  const { user, activeClinic } = useAuth();
  const [connection, setConnection] = useState<HubConnection | null>(null);

  const userId = user?.userId ?? null;
  const clinicId = activeClinic?.id ?? null;

  useEffect(() => {
    if (!userId || !clinicId) {
      // eslint-disable-next-line react-hooks/set-state-in-effect -- resets the connection when auth/clinic is cleared; cleanup of the previous run already ran
      setConnection(null);
      return;
    }

    const state = { disposed: false };
    const isDisposed = (): boolean => state.disposed;
    const hub = new HubConnectionBuilder()
      .withUrl("/hubs/queue", { withCredentials: true })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build();

    void (async () => {
      try {
        await hub.start();
        if (isDisposed()) {
          await stopHub(hub);
          return;
        }
        await hub.invoke("JoinClinic", clinicId);
        if (isDisposed()) {
          await stopHub(hub);
          return;
        }
        setConnection(hub);
      } catch (err: unknown) {
        console.warn("SignalR connect failed", err);
        if (!isDisposed()) {
          setConnection(null);
        }
      }
    })();

    return () => {
      state.disposed = true;
      setConnection(null);
      void stopHub(hub);
    };
  }, [userId, clinicId]);

  return createElement(
    QueueHubContext.Provider,
    { value: { connection } },
    children,
  );
}

// eslint-disable-next-line react-refresh/only-export-components -- hook intentionally colocated with its provider
export function useQueueHub(): QueueHubContextValue {
  return useContext(QueueHubContext);
}
