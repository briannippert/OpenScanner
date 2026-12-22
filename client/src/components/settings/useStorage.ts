import { useCallback, useState } from 'react';
import { apiFetch } from '../common/apiBase';

interface StorageInfo {
    recordingsBytes: number;
    recordingsCount: number;
    databaseBytes: number;
    diskFreeBytes: number;
    diskTotalBytes: number;
}

/** Disk use, and deleting every recording after a confirmation. */
export function useStorage(onRecordingsDeleted?: () => void) {
    const [storage, setStorage] = useState<StorageInfo | null>(null);
    const [confirmDelete, setConfirmDelete] = useState(false);
    const [deleting, setDeleting] = useState(false);

    const fetchStorage = useCallback(async () => {
        try {
            const res = await apiFetch('/api/system/storage');
            if (res.ok) setStorage(await res.json());
        } catch (error) {
            console.error("Failed to fetch storage info", error);
        }
    }, []);

    const handleDeleteAllRecordings = async () => {
        setDeleting(true);
        try {
            const res = await apiFetch('/api/history', { method: 'DELETE' });
            if (res.ok) {
                setConfirmDelete(false);
                onRecordingsDeleted?.();
                await fetchStorage();
            }
        } catch (error) {
            console.error("Failed to delete recordings", error);
        } finally {
            setDeleting(false);
        }
    };

    return { storage, fetchStorage, confirmDelete, setConfirmDelete, deleting, handleDeleteAllRecordings };
}

export type Storage = ReturnType<typeof useStorage>;
