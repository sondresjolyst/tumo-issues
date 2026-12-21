import { Suspense } from 'react';
import { InboxView } from '@/components/inbox/InboxView';

export default function InboxPage() {
    // The view reads the filters from the URL, which needs a Suspense boundary in a static build.
    return (
        <Suspense fallback={<p className="text-sm text-gray-600">Loading...</p>}>
            <InboxView />
        </Suspense>
    );
}
