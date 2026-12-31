// Firebase Auth bridge for the Blazor WASM client (parent login).
// Loads its config from firebase-config.json at runtime; exposes a small
// promise-based API consumed via IJSRuntime. Uses the Firebase COMPAT SDK
// globals (firebase-app-compat.js / firebase-auth-compat.js in index.html),
// which expose the classic `firebase` global namespace.
//
// For automated E2E tests in non-Production environments, pm-config.json can
// optionally enable `testAuth: { enabled: true, secret }`. Production never
// serves this block AND the Production API never maps `/api/v1/test/*` nor
// accepts non-Google-JWKS parent JWTs.

globalThis.pmFirebase = (() => {
  const TEST_SESSION_KEY = 'pm_test_auth_session';

  let initialized = false;
  let app = null;
  let auth = null;
  let googleProvider = null;
  let testAuthConfig = null;
  let testAuthListener = null;
  let loading = null;

  async function loadPmConfig() {
    try {
      const res = await fetch('pm-config.json', { cache: 'no-store' });
      if (res.ok) return await res.json();
    } catch {
      // Missing/unparseable pm-config.json — default to real Firebase.
    }
    return null;
  }

  function readTestSession() {
    try {
      const raw = localStorage.getItem(TEST_SESSION_KEY);
      return raw ? JSON.parse(raw) : null;
    } catch {
      return null;
    }
  }

  function writeTestSession(session) {
    try {
      if (session) {
        localStorage.setItem(TEST_SESSION_KEY, JSON.stringify(session));
      } else {
        localStorage.removeItem(TEST_SESSION_KEY);
      }
    } catch {
      // Ignore storage errors.
    }
  }

  function notifyTestListener(session) {
    if (!testAuthListener) return;
    const shape = session ? _userShape(session) : null;
    try {
      testAuthListener.invokeMethodAsync('OnAuthChanged', shape);
    } catch {
      // Listener disposed.
    }
  }

  async function ensureInit() {
    if (initialized) return;
    if (loading) { await loading; return; }
    loading = (async () => {
      const pmConfig = await loadPmConfig();
      if (pmConfig && pmConfig.testAuth && pmConfig.testAuth.enabled === true) {
        const apiBase = (pmConfig.apiBase || 'http://localhost:5156').replace(/\/+$/, '');
        testAuthConfig = {
          apiBase,
          secret: pmConfig.testAuth.secret || '',
        };
        initialized = true;
        return;
      }

      if (typeof firebase === 'undefined') {
        throw new Error('Firebase SDK not loaded');
      }
      const res = await fetch('firebase-config.json');
      const config = await res.json();
      app = firebase.initializeApp(config);
      auth = firebase.auth();
      googleProvider = new firebase.auth.GoogleAuthProvider();
      initialized = true;
    })();
    try {
      await loading;
    } finally {
      loading = null;
    }
  }

  return {
    // Email/password sign-in. Resolves with { uid, displayName, email }.
    async signInWithEmail(email, password) {
      await ensureInit();
      if (testAuthConfig) {
        const res = await fetch(`${testAuthConfig.apiBase}/api/v1/test/auth/parent-login`, {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            'X-Test-Auth-Secret': testAuthConfig.secret,
          },
          body: JSON.stringify({ email, password }),
        });

        if (!res.ok) {
          let code = `test-auth-failed (${res.status})`;
          try {
            const problem = await res.json();
            if (problem && problem.code) code = problem.code;
            else if (problem && problem.detail) code = problem.detail;
          } catch {
            // Non-JSON error body.
          }
          throw new Error(code);
        }

        const data = await res.json();
        const session = {
          uid: data.uid,
          displayName: data.displayName,
          email: data.email,
          idToken: data.idToken,
        };
        writeTestSession(session);
        notifyTestListener(session);
        return _userShape(session);
      }

      const cred = await auth.signInWithEmailAndPassword(email, password);
      return _userShape(cred.user);
    },

    // Email/password registration. Resolves with { uid, displayName, email }.
    async createAccountWithEmail(email, password) {
      await ensureInit();
      if (testAuthConfig) {
        return await this.signInWithEmail(email, password);
      }

      const cred = await auth.createUserWithEmailAndPassword(email, password);
      if (cred.user && typeof cred.user.sendEmailVerification === 'function') {
        cred.user.sendEmailVerification().catch(() => {
          // Best-effort verification email; do not block sign-in.
        });
      }
      return _userShape(cred.user);
    },

    // Google popup sign-in. Resolves with { uid, displayName, email }.
    async signInWithGoogle() {
      await ensureInit();
      if (testAuthConfig) {
        throw new Error('auth/operation-not-supported-in-test-auth');
      }
      const cred = await auth.signInWithPopup(googleProvider);
      return _userShape(cred.user);
    },

    // Current user's fresh ID token (for API calls). null if signed out.
    // After a page refresh Firebase restores auth state from IndexedDB
    // asynchronously — we subscribe to onAuthStateChanged once and wait for
    // the initial resolution before checking currentUser.
    async getIdToken() {
      await ensureInit();
      if (testAuthConfig) {
        const session = readTestSession();
        return session && session.idToken ? session.idToken : null;
      }

      await new Promise(resolve => {
        const unsub = auth.onAuthStateChanged(() => {
          unsub();
          resolve();
        });
      });
      const user = auth.currentUser;
      if (!user) return null;
      return await user.getIdToken();
    },

    // Subscribe to auth-state changes; .NET callback via DotNetObjectReference.
    onAuthChanged(dotNetRef) {
      ensureInit().then(() => {
        if (testAuthConfig) {
          testAuthListener = dotNetRef;
          notifyTestListener(readTestSession());
          return;
        }
        const unsub = auth.onAuthStateChanged((user) => {
          const shape = user ? _userShape(user) : null;
          dotNetRef.invokeMethodAsync('OnAuthChanged', shape);
        });
        globalThis.__pmFirebaseUnsub = unsub;
      });
    },

    unsubscribe() {
      testAuthListener = null;
      if (globalThis.__pmFirebaseUnsub) {
        globalThis.__pmFirebaseUnsub();
        globalThis.__pmFirebaseUnsub = null;
      }
    },

    async signOut() {
      await ensureInit();
      if (testAuthConfig) {
        writeTestSession(null);
        notifyTestListener(null);
        return;
      }
      await auth.signOut();
    },
  };

  function _userShape(user) {
    return { uid: user.uid, displayName: user.displayName, email: user.email };
  }
})();
