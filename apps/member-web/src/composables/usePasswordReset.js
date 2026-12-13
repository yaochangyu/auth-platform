import { ref } from 'vue';
const API_BASE = import.meta.env.VITE_API_BASE_URL ?? '';
export function usePasswordReset() {
    const isSubmitting = ref(false);
    const error = ref(null);
    const forgotPasswordResult = ref(null);
    const resetPasswordResult = ref(null);
    async function forgotPassword(payload) {
        isSubmitting.value = true;
        error.value = null;
        forgotPasswordResult.value = null;
        try {
            const response = await fetch(`${API_BASE}/api/v1/auth/forgot-password`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(payload),
            });
            const data = await response.json();
            if (response.ok) {
                forgotPasswordResult.value = data;
            }
            else {
                error.value = data;
            }
            return response.ok;
        }
        finally {
            isSubmitting.value = false;
        }
    }
    async function resetPassword(payload) {
        isSubmitting.value = true;
        error.value = null;
        resetPasswordResult.value = null;
        try {
            const response = await fetch(`${API_BASE}/api/v1/auth/reset-password`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(payload),
            });
            const data = await response.json();
            if (response.ok) {
                resetPasswordResult.value = data;
            }
            else {
                error.value = data;
            }
            return response.ok;
        }
        finally {
            isSubmitting.value = false;
        }
    }
    return {
        isSubmitting,
        error,
        forgotPasswordResult,
        resetPasswordResult,
        forgotPassword,
        resetPassword,
    };
}
