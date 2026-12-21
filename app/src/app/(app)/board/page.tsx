import { Suspense } from 'react';
import { BoardView } from '@/components/board/BoardView';

export default function BoardPage() {
    // The view reads the filters from the URL, which needs a Suspense boundary in a static build.
    return (
        <Suspense fallback={<p className="text-sm text-gray-600">Loading...</p>}>
            <BoardView />
        </Suspense>
    );
}
