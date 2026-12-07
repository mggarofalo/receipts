import { useState } from "react";
import { Navigate } from "react-router";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { useAuth } from "@/hooks/useAuth";
import { usePageTitle } from "@/hooks/usePageTitle";
import { isTimeoutError, isNetworkError } from "@/lib/api-client";
import { isAbortError } from "@/lib/auth";
import { parseProblemDetails } from "@/lib/problem-details";
import { consumeLoginFlash } from "@/lib/server-error-bus";
import { SubmitButton } from "@/components/ui/submit-button";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui/form";
import { Input } from "@/components/ui/input";
import { PasswordInput } from "@/components/ui/password-input";
import { Alert, AlertDescription } from "@/components/ui/alert";

const loginSchema = z.object({
  email: z.string().email("Please enter a valid email address"),
  password: z.string().min(8, "Password must be at least 8 characters"),
});

type LoginFormValues = z.infer<typeof loginSchema>;

// The server words a refused sign-in itself, in the OAuth body's `error_description` ("Account is
// locked…" for a locked account; one shared text for an unknown email and a wrong password), so
// showing it reveals nothing the response does not.
function refusalReason(err: unknown): string | null {
  if (err == null || typeof err !== "object") return null;
  const description = (err as { error_description?: unknown })
    .error_description;
  return typeof description === "string" && description.trim() !== ""
    ? description
    : null;
}

export function Login() {
  usePageTitle("Sign In");
  const { user, mustResetPassword, login } = useAuth();
  const [error, setError] = useState<string | null>(null);
  // Session-scoped notice surfaced when the api-client middleware bounces
  // the user here after a failed token refresh (RECEIPTS-740). Lazy
  // initializer so the consume-on-read happens exactly once on mount;
  // putting it in useEffect would re-render and re-consume (and the
  // consume side-effect inside useState is fine because StrictMode runs
  // the initializer once per state slot in production).
  const [flash] = useState<string | null>(() => consumeLoginFlash());

  const form = useForm<LoginFormValues>({
    resolver: zodResolver(loginSchema),
    defaultValues: { email: "", password: "" },
  });

  if (user && mustResetPassword) {
    return <Navigate to="/change-password" replace />;
  }

  if (user) {
    return <Navigate to="/" replace />;
  }

  async function onSubmit(values: LoginFormValues) {
    setError(null);
    try {
      await login(values.email, values.password);
    } catch (err) {
      if (isAbortError(err)) return;
      const status = parseProblemDetails(err)?.status;
      if (status === 429) {
        setError("Too many sign-in attempts. Please wait and try again.");
      } else if (typeof status === "number" && status >= 500) {
        setError("Sign in is temporarily unavailable. Please try again.");
      } else if (isTimeoutError(err)) {
        setError(
          "Request timed out. Please check your connection and try again.",
        );
      } else if (isNetworkError(err) || err instanceof TypeError) {
        setError(
          "Unable to reach the server. Please check your connection and try again.",
        );
      } else {
        setError(
          refusalReason(err) ?? "Invalid email or password. Please try again.",
        );
      }
    }
  }

  return (
    <div className="auth-card">
      <h1 className="auth-title">Sign in</h1>
      <p className="auth-sub">Welcome back</p>
      {flash && !error && (
        <Alert className="mb-4">
          <AlertDescription>{flash}</AlertDescription>
        </Alert>
      )}
      {error && (
        <Alert variant="destructive" className="mb-4">
          <AlertDescription>{error}</AlertDescription>
        </Alert>
      )}
      <Form {...form}>
        <form onSubmit={form.handleSubmit(onSubmit)} className="auth-form">
          <FormField
            control={form.control}
            name="email"
            render={({ field }) => (
              <FormItem>
                <FormLabel required>Email</FormLabel>
                <FormControl>
                  <Input
                    type="email"
                    placeholder="name@example.com"
                    autoComplete="email"
                    {...field}
                  />
                </FormControl>
                <FormMessage />
              </FormItem>
            )}
          />
          <FormField
            control={form.control}
            name="password"
            render={({ field }) => (
              <FormItem>
                <FormLabel required>Password</FormLabel>
                <FormControl>
                  <PasswordInput
                    placeholder="Enter your password"
                    autoComplete="current-password"
                    {...field}
                  />
                </FormControl>
                <FormMessage />
              </FormItem>
            )}
          />
          <SubmitButton
            isSubmitting={form.formState.isSubmitting}
            label="Sign in"
            loadingLabel="Signing in…"
            className="w-full"
          />
        </form>
      </Form>
    </div>
  );
}
