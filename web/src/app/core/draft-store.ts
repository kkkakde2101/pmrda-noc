import { Injectable } from '@angular/core';
import { TreeInventoryItem } from './models';

/** The unfinished application, kept on this device while the citizen is away on the bank's page. */
export interface ApplicationDraft {
  draftRef: string;
  paymentId: string;
  details: Record<string, unknown>;
  trees: TreeInventoryItem[];
  proposedPlantation: string;
  files: Record<number, File>;
  undertakingAgreed: boolean;
}

/** Uses IndexedDB because session/local storage cannot hold the chosen files. One draft per user. */
@Injectable({ providedIn: 'root' })
export class DraftStore {
  save(userId: number, draft: ApplicationDraft): Promise<unknown> {
    return this.run('readwrite', (s) => s.put(draft, userId));
  }

  load(userId: number): Promise<ApplicationDraft | undefined> {
    return this.run('readonly', (s) => s.get(userId));
  }

  clear(userId: number): Promise<unknown> {
    return this.run('readwrite', (s) => s.delete(userId));
  }

  private async run<T>(mode: IDBTransactionMode, action: (store: IDBObjectStore) => IDBRequest<T>): Promise<T> {
    const db = await new Promise<IDBDatabase>((resolve, reject) => {
      const open = indexedDB.open('pmrda-noc', 1);
      open.onupgradeneeded = () => open.result.createObjectStore('drafts');
      open.onsuccess = () => resolve(open.result);
      open.onerror = () => reject(open.error);
    });
    try {
      return await new Promise<T>((resolve, reject) => {
        const tx = db.transaction('drafts', mode);
        const request = action(tx.objectStore('drafts'));
        tx.oncomplete = () => resolve(request.result);
        tx.onabort = () => reject(tx.error);
      });
    } finally {
      db.close();
    }
  }
}
