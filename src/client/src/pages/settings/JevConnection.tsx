import {
  useCheckJevConnection,
  useJevConnectionStatus,
} from "@/hooks/useJevConnection";
import { Card, CardHeader, CardTitle, CardContent } from "@/components/ui/card";

const statusLabels = {
  missing: "Not configured",
  disabled: "Disabled",
  configuredUnverified: "Not checked",
  connected: "Connected",
  invalid: "Invalid credentials",
  unavailable: "Unavailable",
};
export function JevConnection() {
  const status = useJevConnectionStatus();
  const check = useCheckJevConnection();
  const data = status.isError || status.isFetching ? undefined : status.data;
  const configured = data && !["missing", "disabled"].includes(data.state);
  return (
    <Card className="mt-6">
      <CardHeader>
        <CardTitle>Jev connection</CardTitle>
      </CardHeader>
      <CardContent className="space-y-3">
        <p className="text-sm text-muted-foreground">
          Classification assistance is not enabled.
        </p>
        <details className="text-sm">
          <summary className="cursor-pointer font-medium">Setup</summary>
          <p className="mt-2 text-muted-foreground">
            Create a Jev API key and set TYPESAFE_API_KEY in the API server
            environment. Restart the API, then check the connection.
          </p>
        </details>
        {status.isPending && <p role="status">Loading connection status…</p>}
        {status.isError && <p role="alert">Connection status unavailable.</p>}
        {data && (
          <p role="status">
            {check.isPending
              ? "Checking connection…"
              : check.isError
                ? "Unavailable"
                : statusLabels[data.state]}
          </p>
        )}
        {configured && (
          <button
            className="btn"
            disabled={check.isPending}
            onClick={() => check.mutate()}
          >
            Check connection
          </button>
        )}
        {check.isError && (
          <p role="alert">Connection check unavailable. Try again.</p>
        )}
        {data?.state === "connected" && !check.isPending && !check.isError && (
          <section aria-label="Available Jev models">
            <h3>Available models</h3>
            <ul>
              {data.models.map((model) => (
                <li key={model}>{model}</li>
              ))}
            </ul>
          </section>
        )}
      </CardContent>
    </Card>
  );
}
