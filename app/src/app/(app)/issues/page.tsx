import { Suspense } from 'react';
import { IssueListView } from '@/components/issues/IssueListView';

export default function IssuesPage() {
    // The view reads the filters from the URL, which needs a Suspense boundary in a static build.
    return (
        <Suspense fallback={<p className="text-sm text-gray-600">Loading...</p>}>
            <IssueListView />
        </Suspense>
    );
}
