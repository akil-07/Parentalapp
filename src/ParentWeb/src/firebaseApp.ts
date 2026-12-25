import { initializeApp } from 'firebase/app';
import {
  getAuth,
  GoogleAuthProvider,
  signInWithPopup,
  signOut,
  type User,
} from 'firebase/auth';

export const FIREBASE_DB_URL =
  'https://my-kids-208c7-default-rtdb.asia-southeast1.firebasedatabase.app';

export const PRIMARY_PARENT_EMAIL = 'akilsudhagar7@gmail.com';

const firebaseConfig = {
  apiKey: 'AIzaSyB72nXahsyGCXuJWMMpC6H_W1qVGtZL7Iw',
  authDomain: 'my-kids-208c7.firebaseapp.com',
  databaseURL: FIREBASE_DB_URL,
  projectId: 'my-kids-208c7',
  storageBucket: 'my-kids-208c7.firebasestorage.app',
  messagingSenderId: '152606838190',
  appId: '1:152606838190:web:f6707401de16b00da7cc3f',
  measurementId: 'G-7HNSP79DPV',
};

const app = initializeApp(firebaseConfig);
export const auth = getAuth(app);

const googleProvider = new GoogleAuthProvider();
googleProvider.setCustomParameters({ prompt: 'select_account' });

export async function signInWithGoogle(): Promise<User> {
  const result = await signInWithPopup(auth, googleProvider);
  return result.user;
}

export async function signOutParent(): Promise<void> {
  await signOut(auth);
}

export async function verifyIsParent(user: User): Promise<boolean> {
  const email = (user.email ?? '').trim().toLowerCase();
  if (!email) return false;
  if (email === PRIMARY_PARENT_EMAIL) return true;

  try {
    const token = await user.getIdToken();
    const encoded = email.replace(/\./g, ',');
    const res = await fetch(
      `${FIREBASE_DB_URL}/allowedParents/${encodeURIComponent(encoded)}.json?auth=${encodeURIComponent(token)}`
    );
    if (!res.ok) return false;
    const val = await res.json();
    return val === true;
  } catch {
    return false;
  }
}
