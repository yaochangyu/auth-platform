import { ref } from 'vue';
const API_BASE = import.meta.env.VITE_API_BASE_URL ?? '';
export function useChangePassword() {
    const isSubmitting = ref(false);
    const error = ref(null);
    const result = ref(null);
    async function changePassword(payload) {
        isSubmitting.value = true;
        error.value = null;
        result.value = null;
        try {
            const response = await fetch(`${API_BASE}/api/v1/member/password`, {
                method: 'PUT',
                headers: { 'Content-Type': 'application/json' },
                credentials: 'include',
                body: JSON.stringify(payload),
            });
            const data = await response.json();
            if (response.ok) {
                result.value = data;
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
    return { isSubmitting, error, result, changePassword };
}
