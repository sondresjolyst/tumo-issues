import { Suspense } from 'react';
import { ReposView } from '@/components/repos/ReposView';

export default function ReposPage() {
    // The view reads the sort from the URL, which needs a Suspense boundary in a static build.
    return (
        <Suspense fallback={<p className="text-sm text-gray-600">Loading...</p>}>
            <ReposView />
        </Suspense>
    );
}
