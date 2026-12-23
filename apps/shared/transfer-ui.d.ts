interface LocalTransferUI {
  createTransferList(container: HTMLElement, options?: {
    selfLabel?: string;
    emptyText?: string;
    onCancel?: (id: string) => void;
    onSave?: (id: string) => void;
  }): { sync(activities: unknown[]): void; clear(): void };
}
declare const LocalTransferUI: LocalTransferUI;
export default LocalTransferUI;
