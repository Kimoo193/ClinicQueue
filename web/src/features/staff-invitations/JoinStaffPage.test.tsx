import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";

import { AuthProviderForTest, type AuthContextValue } from "@/features/auth/AuthProvider";
import type { AuthUser } from "@/features/auth/types";

import { JoinStaffPage } from "./JoinStaffPage";

const signedInUser = { userId: "u1", roles: [], termsAcceptanceRequired: false } as unknown as AuthUser;

function auth(overrides: Partial<AuthContextValue> = {}): AuthContextValue {
  return {
    user: null,
    memberships: [],
    activeClinic: null,
    isLoading: false,
    login: vi.fn().mockResolvedValue({ kind: "ready", homePath: "/reception" }),
    register: vi.fn(),
    logout: vi.fn(),
    switchClinic: vi.fn().mockResolvedValue("/reception"),
    acceptTerms: vi.fn(),
    ...overrides,
  };
}

function renderAt(path: string, value: AuthContextValue) {
  const router = createMemoryRouter(
    [
      { path: "/join-staff", element: <JoinStaffPage /> },
      { path: "/reception", element: <p>reception home</p> },
      { path: "/login", element: <p>login page</p> },
    ],
    { initialEntries: [path] },
  );
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <AuthProviderForTest value={value}>
        <RouterProvider router={router} />
      </AuthProviderForTest>
    </QueryClientProvider>,
  );
  return router;
}

type Route = { status: number; body?: unknown };

function mockFetch(routes: Record<string, Route>) {
  const spy = vi.fn((input: string) => {
    const key = Object.keys(routes).find((k) => input.startsWith(k));
    const next: Route = (key ? routes[key] : undefined) ?? { status: 500 };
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

function passwordFields() {
  const [password, confirm] = Array.from(document.querySelectorAll<HTMLInputElement>("input[type=password]"));
  if (!password || !confirm) throw new Error("password fields not rendered");
  return { password, confirm };
}

const PREVIEW = "/api/v1/staff-invitations/preview";
const validPreview: Route = { status: 200, body: { clinicName: "Dr Ghada Clinic", role: "Receptionist" } };

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("JoinStaffPage", () => {
  it("shows a generic alert when the link has no code", () => {
    renderAt("/join-staff", auth());
    expect(screen.getByRole("alert")).toBeInTheDocument();
  });

  it("shows a generic alert when the code is invalid", async () => {
    mockFetch({ [PREVIEW]: { status: 404 } });
    renderAt("/join-staff?code=bad", auth());
    expect(await screen.findByRole("alert")).toBeInTheDocument();
  });

  it("signed out: creates the account with the code, signs in to that clinic and goes home", async () => {
    const fetchSpy = mockFetch({
      [PREVIEW]: validPreview,
      "/api/v1/auth/staff-invitations/redeem-new": {
        status: 201,
        body: { userId: "u1", clinicId: "c1", role: "Receptionist" },
      },
    });
    const value = auth();
    const user = userEvent.setup();
    const router = renderAt("/join-staff?code=abc-123", value);

    expect(await screen.findByText(/Dr Ghada Clinic/)).toBeInTheDocument();
    await user.type(screen.getByLabelText(/Email or phone/), "new.staff@example.com");
    const { password, confirm } = passwordFields();
    await user.type(password, "Password123!");
    await user.type(confirm, "Password123!");
    await user.click(screen.getByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: /Create account and join/ }));

    await waitFor(() => { expect(router.state.location.pathname).toBe("/reception"); });
    const call = fetchSpy.mock.calls.find(([url]) => url.includes("redeem-new")) as unknown as [string, RequestInit];
    expect(JSON.parse(call[1].body as string)).toMatchObject({
      code: "abc-123",
      emailOrPhone: "new.staff@example.com",
      acceptTerms: true,
      termsVersion: "2026-11",
    });
    expect(value.login).toHaveBeenCalledWith("new.staff@example.com", "Password123!", "c1");
  });

  it("explains an already-registered identifier and offers sign in that returns to this page", async () => {
    mockFetch({
      [PREVIEW]: validPreview,
      "/api/v1/auth/staff-invitations/redeem-new": { status: 409, body: { title: "Already registered" } },
    });
    const user = userEvent.setup();
    renderAt("/join-staff?code=abc", auth());

    await screen.findByText(/Dr Ghada Clinic/);
    await user.type(screen.getByLabelText(/Email or phone/), "taken@example.com");
    const { password, confirm } = passwordFields();
    await user.type(password, "Password123!");
    await user.type(confirm, "Password123!");
    await user.click(screen.getByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: /Create account and join/ }));

    expect(await screen.findByRole("alert")).toHaveTextContent(/already registered/i);
    const signIn = screen.getByRole("link", { name: /log in|sign in/i });
    expect(signIn.getAttribute("href")).toBe(`/login?returnTo=${encodeURIComponent("/join-staff?code=abc")}`);
  });

  it("signed in: joins with one click and switches to the clinic", async () => {
    mockFetch({
      [PREVIEW]: validPreview,
      "/api/v1/staff-invitations/redeem": { status: 200, body: { clinicId: "c1", role: "Receptionist" } },
    });
    const value = auth({ user: signedInUser });
    const user = userEvent.setup();
    const router = renderAt("/join-staff?code=abc", value);

    await user.click(await screen.findByRole("button", { name: /Join Dr Ghada Clinic as Receptionist/ }));

    await waitFor(() => { expect(router.state.location.pathname).toBe("/reception"); });
    expect(value.switchClinic).toHaveBeenCalledWith("c1");
  });
});
