import { ref } from 'vue';
const API_BASE = import.meta.env.VITE_API_BASE_URL ?? '';
export function useVerification() {
    const isVerifying = ref(false);
    const error = ref(null);
    const result = ref(null);
    async function verifyEmail(verificationToken) {
        isVerifying.value = true;
        error.value = null;
        result.value = null;
        try {
            const response = await fetch(`${API_BASE}/api/v1/auth/verify-email`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ verificationToken }),
            });
            const data = await response.json();
            if (response.ok) {
                result.value = data;
            }
            else {
                error.value = data;
            }
        }
        finally {
            isVerifying.value = false;
        }
    }
    return { isVerifying, error, result, verifyEmail };
}
