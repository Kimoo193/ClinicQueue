import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";

import { ActivatePage } from "./ActivatePage";
import { RegisterError } from "./api";
import { RegisterPage } from "./RegisterPage";
import { AuthProviderForTest, type AuthContextValue } from "./AuthProvider";

function auth(overrides: Partial<AuthContextValue> = {}): AuthContextValue {
  return {
    user: null,
    memberships: [],
    activeClinic: null,
    isLoading: false,
    login: vi.fn().mockResolvedValue({ kind: "ok", homePath: "/app/queue" }),
    register: vi.fn(),
    logout: vi.fn(),
    switchClinic: vi.fn(),
    acceptTerms: vi.fn(),
    ...overrides,
  };
}

function renderRoutes(initialPath: string, value: AuthContextValue) {
  const router = createMemoryRouter(
    [
      { path: "/activate", element: <ActivatePage /> },
      { path: "/register", element: <RegisterPage /> },
      { path: "/app/queue", element: <p>patient home</p> },
    ],
    { initialEntries: [initialPath] },
  );
  render(
    <AuthProviderForTest value={value}>
      <RouterProvider router={router} />
    </AuthProviderForTest>,
  );
  return router;
}

function mockFetch(responses: Array<{ status: number; body?: unknown }>) {
  const queue = [...responses];
  const spy = vi.fn(() => {
    const next = queue.shift() ?? { status: 500 };
    return Promise.resolve(
      new Response(next.body === undefined ? null : JSON.stringify(next.body), {
        status: next.status,
        headers: { "Content-Type": "application/json" },
      }),
    );
  });
  vi.stubGlobal("fetch", spy);
  return spy;
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("ActivatePage", () => {
  it("prefills the phone, then activates with code, password and terms and signs in", async () => {
    const user = userEvent.setup();
    const fetchSpy = mockFetch([
      { status: 202, body: { status: "code_sent_if_eligible" } },
      { status: 200, body: { userId: "u1" } },
    ]);
    const value = auth();
    const router = renderRoutes("/activate?phone=01012345678", value);

    expect(screen.getByLabelText("Phone number")).toHaveValue("01012345678");
    await user.click(screen.getByRole("button", { name: "Send code" }));

    await user.type(await screen.findByLabelText("Verification code"), "123456");
    await user.type(screen.getByLabelText("New password"), "Password123!");
    const submit = screen.getByRole("button", { name: "Activate account" });
    expect(submit).toBeDisabled();
    await user.click(screen.getByRole("checkbox"));
    await user.click(submit);

    await waitFor(() => { expect(router.state.location.pathname).toBe("/app/queue"); });
    expect(value.login).toHaveBeenCalledWith("01012345678", "Password123!");
    const completeCall = fetchSpy.mock.calls[1] as unknown as [string, RequestInit];
    expect(completeCall[0]).toBe("/api/v1/auth/phone-verification/complete");
    expect(JSON.parse(completeCall[1].body as string)).toMatchObject({
      phone: "01012345678",
      code: "123456",
      acceptTerms: true,
      termsVersion: "2026-11",
    });
  });

  it("shows a generic error in an alert for a wrong code", async () => {
    const user = userEvent.setup();
    mockFetch([
      { status: 202 },
      { status: 400, body: { title: "Invalid or expired code" } },
    ]);
    renderRoutes("/activate?phone=01012345678", auth());

    await user.click(screen.getByRole("button", { name: "Send code" }));
    await user.type(await screen.findByLabelText("Verification code"), "000000");
    await user.type(screen.getByLabelText("New password"), "Password123!");
    await user.click(screen.getByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: "Activate account" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("Invalid or expired code.");
  });

  it("tells the user when SMS verification is unavailable", async () => {
    const user = userEvent.setup();
    mockFetch([{ status: 503, body: { title: "SMS verification is not available" } }]);
    renderRoutes("/activate", auth());

    await user.type(screen.getByLabelText("Phone number"), "01012345678");
    await user.click(screen.getByRole("button", { name: "Send code" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("not available right now");
  });
});

describe("RegisterPage offline record guidance", () => {
  it("links to /activate with the phone when the API reports offline_record_exists", async () => {
    const user = userEvent.setup();
    const register = vi
      .fn()
      .mockRejectedValue(new RegisterError("Account exists", "offline_record_exists"));
    renderRoutes("/register", auth({ register }));

    await user.type(screen.getByLabelText("Email or phone"), "01012345678");
    await user.type(screen.getByLabelText("Password"), "Password123!");
    await user.click(screen.getByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: "Register" }));

    const link = await screen.findByRole("link", {
      name: "Verify your phone to activate your account",
    });
    expect(link).toHaveAttribute("href", "/activate?phone=01012345678");
    expect(screen.getByRole("alert")).toBeInTheDocument();
  });
});
